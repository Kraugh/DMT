using System.Text.Json;
using DMT.Inventory;
using Microsoft.Data.Sqlite;

internal static class WarrantyTests
{
    public static void Run(string root, Action<bool,string> check)
    {
        var db=Path.Combine(root,"warranty.sqlite");var store=new InventoryStore(db);
        var now=DateTimeOffset.Parse("2026-12-03T12:00:00Z");var today=new DateOnly(2026,12,3);
        var raw=JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion="1.0",snapshotId="warranty-fixture",collectedAt="2026-12-03T10:00:00Z",
            device=new{status="ok",data=new{manufacturer="Dell Inc.",systemUuid="dddddddd-dddd-dddd-dddd-dddddddddddd",biosSerialNumber="TAG0001",hostname="WARRANTY-TEST"}}});
        store.Import(raw,"one","site","fixture.json");store.Import(raw,"two","site","fixture.json");
        check(store.Warranties("one",today,now).Single().Status=="unknown","warranty_missing_is_unknown");
        var asset=store.Warranties("one",today,now).Single().AssetId;
        WarrantyChange Change(params WarrantyCoverage[] coverage)=>new("TAG0001","Verified supplier export",now,coverage);
        WarrantyCoverage Hardware(string end,string start="2025-01-01")=>new("hardware","Hardware service",start,end);
        void Reject(Action action,string expected){try{action();throw new Exception("expected_"+expected);}catch(InvalidDataException e){check(e.Message==expected,expected);}}
        var first=Change(Hardware("2027-01-02"),new("accidental","Accidental cover","2025-01-01","2030-01-01"));
        store.SaveWarranties("one",[first],now);
        var row=store.Warranties("one",today,now).Single();
        check(row.Status=="due30"&&row.DaysRemaining==30&&row.EndDate=="2027-01-02","hardware_does_not_inherit_accidental_expiry");
        check(store.Warranties("two",today,now).Single().Status=="unknown","warranty_tenant_isolation");
        store.SaveWarranties("one",[first],now);check(store.WarrantyHistory("one",asset).Count==1,"warranty_idempotent_import");
        store.SetWarrantyDecision("one",asset,"extend",now);
        store.SaveWarranties("one",[Change(Hardware("2027-01-03")) with{VerifiedAt=now.AddMinutes(1)}],now.AddMinutes(1));
        check(store.Warranties("one",today,now).Single() is{Status:"due60",DaysRemaining:31,Decision:"extend"},"warranty_boundary_and_refresh_preserves_decision");
        store.SaveWarranties("one",[Change(Hardware("2025-01-02")) with{VerifiedAt=now.AddDays(-40)}],now);
        check(store.Warranties("one",today,now).Single().Status=="due60","older_verification_cannot_override_newer");
        Reject(()=>store.SaveWarranties("one",[Change(Hardware("2027-02-01")),Change(Hardware("2027-02-01")) with{ServiceTag="UNKNOWN"}],now),"warranty_tag_unknown_or_ambiguous");
        check(store.WarrantyHistory("one",asset).Count==3,"warranty_batch_rollback");
        Reject(()=>store.SaveWarranties("one",[Change(Hardware("2025-01-01","2026-01-01"))],now),"invalid_warranty_coverage");
        Reject(()=>store.SaveWarranties("one",[Change(Hardware("2027-01-01")) with{VerifiedAt=now.AddDays(1)}],now),"invalid_warranty_observation");
        Reject(()=>store.SetWarrantyDecision("one",asset,"delete",now),"invalid_warranty_decision");
        store.SaveWarranties("one",[Change(Hardware("2027-01-02"),Hardware("2027-03-03","2027-01-03")) with{VerifiedAt=now.AddMinutes(2)}],now);
        check(store.Warranties("one",today,now).Single() is{Status:"due90",DaysRemaining:90},"contiguous_hardware_extensions_combined");
        store.SaveWarranties("one",[Change(Hardware("2027-01-02"),Hardware("2027-03-03","2027-01-04")) with{VerifiedAt=now.AddMinutes(3)}],now);
        check(store.Warranties("one",today,now).Single().DaysRemaining==30,"coverage_gap_not_silently_bridged");
        check(store.Warranties("one",new DateOnly(2027,1,2),now).Single().Status=="due30","expiry_day_still_covered");
        check(store.Warranties("one",new DateOnly(2027,1,3),now).Single().Status=="expired","expiry_day_after_expired_even_with_future_extension");
        check(store.Warranties("one",today,now.AddDays(31)).Single().Stale,"warranty_stale_visible");
        store.SaveWarranties("one",[Change(Hardware("2027-03-04")) with{VerifiedAt=now.AddMinutes(4)}],now);
        check(store.Warranties("one",today,now).Single().Status=="covered","warranty_day91");
        store.SaveWarranties("one",[Change(Hardware("2027-03-04","2027-01-01")) with{VerifiedAt=now.AddMinutes(5)}],now);
        check(store.Warranties("one",today,now).Single().Status=="future","future_only_not_reported_as_covered");
        // Simulate a genuine v1 installation, then migrate without changing inventory/raw bytes.
        SqliteConnection.ClearAllPools();
        using(var c=new SqliteConnection("Data Source="+db)){c.Open();using var cmd=c.CreateCommand();cmd.CommandText="DROP TABLE warranty_decisions;DROP TABLE warranty_observations;PRAGMA user_version=1;";cmd.ExecuteNonQuery();}
        store=new InventoryStore(db);
        check(store.Systems("one").Count==1&&store.Warranties("one",today,now).Single().Status=="unknown","v1_to_v2_inventory_preserved");
        using(var c=new SqliteConnection("Data Source="+db)){c.Open();using var cmd=c.CreateCommand();cmd.CommandText="SELECT raw_json FROM snapshots WHERE tenant='one'";check(((byte[])cmd.ExecuteScalar()!).SequenceEqual(raw),"warranty_migration_original_bytes_unchanged");}
        store.SaveWarranties("one",[Change()],now);
        check(store.Warranties("one",today,now).Single() is{Status:"unknown",VerifiedAt:not null},"confirmed_no_coverage_not_fabricated_expiry");
    }
}
