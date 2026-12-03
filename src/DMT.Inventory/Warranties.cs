using System.Globalization;
using System.Text.Json;

namespace DMT.Inventory;

public sealed record WarrantyCoverage(string Kind, string Name, string StartDate, string EndDate);
public sealed record WarrantyChange(string ServiceTag, string Source, DateTimeOffset VerifiedAt, WarrantyCoverage[] Coverages);
public sealed record WarrantyObservation(string Id, string VerifiedAt, string RecordedAt, string Source, WarrantyCoverage[] Coverages);
public sealed record WarrantyRow(string AssetId, string Hostname, string ServiceTag, string LastSeen, string Status,
    string? EndDate, int? DaysRemaining, string? Source, string? VerifiedAt, bool Stale, string Decision, WarrantyCoverage[] Coverages);

public sealed partial class InventoryStore
{
    // A verification is a complete set of coverages for a tag, not a patch of individual services.
    // Old observations are retained. Decision is separate and survives later supplier refreshes.
    public void SaveWarranties(string tenant, IReadOnlyList<WarrantyChange> changes, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(tenant)) throw new InvalidDataException("tenant_required");
        if (changes is null || changes.Count is < 1 or > 1000) throw new InvalidDataException("invalid_warranty_batch");
        using var connection = Open(); using var transaction = connection.BeginTransaction();
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            if (change is null) throw new InvalidDataException("invalid_warranty_observation");
            var tag = change.ServiceTag?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(tag) || tag.Length > 64 || !tags.Add(tag) || change.Source is null ||
                string.IsNullOrWhiteSpace(change.Source) || change.Source.Length > 1000 ||
                change.VerifiedAt > now.AddMinutes(5) || change.VerifiedAt.Year < 2000 || change.Coverages is null || change.Coverages.Length > 100)
                throw new InvalidDataException("invalid_warranty_observation");
            foreach (var coverage in change.Coverages)
            {
                if (coverage is null || coverage.Kind is not ("hardware" or "accidental" or "other") ||
                    string.IsNullOrWhiteSpace(coverage.Name) || coverage.Name.Length > 200 ||
                    !TryDate(coverage.StartDate, out var start) || !TryDate(coverage.EndDate, out var end) || start > end)
                    throw new InvalidDataException("invalid_warranty_coverage");
            }
            // Do not guess identity from hostname, or attach a Dell warranty to another manufacturer.
            using var query = Command(connection, transaction, """
                SELECT asset_id FROM current_snapshots WHERE tenant=$tenant
                  AND upper(trim(serial))=$tag AND lower(manufacturer) LIKE '%dell%'
                """, ("tenant", tenant), ("tag", tag));
            var matches = new List<string>(); using (var reader = query.ExecuteReader()) while (reader.Read()) matches.Add(reader.GetString(0));
            if (matches.Count != 1) throw new InvalidDataException("warranty_tag_unknown_or_ambiguous");
            var json = JsonSerializer.Serialize(change.Coverages);
            var verified = change.VerifiedAt.ToUniversalTime().ToString("O");
            var duplicate = Scalar(connection, transaction, """
                SELECT 1 FROM warranty_observations WHERE tenant=$tenant AND asset_id=$asset
                AND verified_at=$verified AND source=$source AND coverages_json=$json
                """, ("tenant", tenant), ("asset", matches[0]), ("verified", verified), ("source", change.Source.Trim()), ("json", json));
            if (duplicate != null) continue;
            Execute(connection, transaction, "INSERT INTO warranty_observations VALUES($tenant,$asset,$id,$verified,$recorded,$source,$json)",
                ("tenant", tenant), ("asset", matches[0]), ("id", Guid.NewGuid().ToString("N")), ("verified", verified),
                ("recorded", now.ToUniversalTime().ToString("O")), ("source", change.Source.Trim()), ("json", json));
        }
        transaction.Commit();
    }

    public IReadOnlyList<WarrantyObservation> WarrantyHistory(string tenant, string asset) => Query("""
        SELECT id,verified_at,recorded_at,source,coverages_json FROM warranty_observations
        WHERE tenant=$tenant AND asset_id=$asset ORDER BY verified_at DESC,recorded_at DESC,id DESC
        """, ("tenant", tenant), ("asset", asset)).Select(r => new WarrantyObservation((string)r["id"]!, (string)r["verified_at"]!,
            (string)r["recorded_at"]!, (string)r["source"]!, JsonSerializer.Deserialize<WarrantyCoverage[]>((string)r["coverages_json"]!)!)).ToArray();

    public void SetWarrantyDecision(string tenant, string asset, string decision, DateTimeOffset now)
    {
        if (decision is not ("none" or "review" or "extend" or "replace" or "retired")) throw new InvalidDataException("invalid_warranty_decision");
        using var connection = Open();
        if (Scalar(connection, null, "SELECT 1 FROM assets WHERE tenant=$tenant AND id=$asset", ("tenant", tenant), ("asset", asset)) == null)
            throw new InvalidDataException("unknown_asset");
        Execute(connection, null, """
            INSERT INTO warranty_decisions VALUES($tenant,$asset,$decision,$updated)
            ON CONFLICT(tenant,asset_id) DO UPDATE SET decision=excluded.decision,updated_at=excluded.updated_at
            """, ("tenant", tenant), ("asset", asset), ("decision", decision), ("updated", now.ToUniversalTime().ToString("O")));
    }

    public IReadOnlyList<WarrantyRow> Warranties(string tenant, DateOnly today, DateTimeOffset now)
    {
        var rows = Query("""
            SELECT s.asset_id,s.hostname,s.serial,s.collected_at,w.source,w.verified_at,w.coverages_json,d.decision
            FROM current_snapshots s LEFT JOIN warranty_observations w ON w.tenant=s.tenant AND w.asset_id=s.asset_id
            AND NOT EXISTS(SELECT 1 FROM warranty_observations n WHERE n.tenant=w.tenant AND n.asset_id=w.asset_id AND
              (n.verified_at>w.verified_at OR (n.verified_at=w.verified_at AND n.recorded_at>w.recorded_at) OR
              (n.verified_at=w.verified_at AND n.recorded_at=w.recorded_at AND n.id>w.id)))
            LEFT JOIN warranty_decisions d ON d.tenant=s.tenant AND d.asset_id=s.asset_id
            WHERE s.tenant=$tenant AND lower(s.manufacturer) LIKE '%dell%' ORDER BY s.hostname,s.asset_id
            """, ("tenant", tenant));
        return rows.Select(r =>
        {
            var coverages = r["coverages_json"] is string json ? JsonSerializer.Deserialize<WarrantyCoverage[]>(json)! : [];
            var intervals = coverages.Where(c => c.Kind == "hardware").OrderBy(c => c.StartDate, StringComparer.Ordinal).ToArray();
            DateOnly? until = null; bool future = false;
            foreach (var coverage in intervals)
            {
                var start = DateOnly.ParseExact(coverage.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                var end = DateOnly.ParseExact(coverage.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (start > today && (until == null || start.DayNumber > until.Value.DayNumber + 1)) { future = true; continue; }
                if (end >= today && (until == null || end > until)) until = end;
            }
            var days = until?.DayNumber - today.DayNumber;
            var status = until != null ? days <= 30 ? "due30" : days <= 60 ? "due60" : days <= 90 ? "due90" : "covered"
                : intervals.Any(c => DateOnly.ParseExact(c.EndDate,"yyyy-MM-dd",CultureInfo.InvariantCulture) < today) ? "expired" : future ? "future" : "unknown";
            if (until == null && status == "expired") until = intervals.Select(c => DateOnly.ParseExact(c.EndDate,"yyyy-MM-dd",CultureInfo.InvariantCulture)).Where(d=>d<today).Max();
            var verified = r["verified_at"] as string;
            return new WarrantyRow((string)r["asset_id"]!, (string)r["hostname"]!, (string?)r["serial"] ?? "", (string)r["collected_at"]!,
                status, until?.ToString("yyyy-MM-dd"), until?.DayNumber - today.DayNumber, r["source"] as string, verified,
                verified != null && now - DateTimeOffset.Parse(verified, CultureInfo.InvariantCulture) > TimeSpan.FromDays(30),
                r["decision"] as string ?? "none", coverages);
        }).OrderBy(r => r.Status == "unknown" ? 2 : r.Status == "covered" ? 1 : 0).ThenBy(r=>r.EndDate).ThenBy(r=>r.Hostname).ToArray();
    }

    private static bool TryDate(string? value, out DateOnly date) => DateOnly.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date);
}
