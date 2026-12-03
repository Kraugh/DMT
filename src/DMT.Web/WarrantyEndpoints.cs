using System.Text;
using DMT.Inventory;
using Microsoft.AspNetCore.Antiforgery;

namespace DMT.Web;

public static class WarrantyEndpoints
{
    private sealed record DecisionChange(string AssetId, string Decision);
    public static void Map(WebApplication app, InventoryStore store, string tenant, bool installed, bool control)
    {
        var page = app.MapGet("/warranties", () => Results.File(Path.Combine(AppContext.BaseDirectory,"wwwroot","warranties.html"),"text/html; charset=utf-8"));
        if (installed) page.RequireAuthorization();
        app.MapGet("/warranties.js", () => Results.File(Path.Combine(AppContext.BaseDirectory,"wwwroot","warranties.js"),"text/javascript; charset=utf-8"));
        app.MapGet("/api/warranties", () => store.Warranties(tenant, DateOnly.FromDateTime(DateTime.Today), DateTimeOffset.UtcNow));
        app.MapGet("/api/warranties/{asset}/history", (string asset) => store.WarrantyHistory(tenant,asset));
        app.MapGet("/api/warranties.csv", () =>
        {
            var csv = new StringBuilder("hostname,service_tag,status,hardware_coverage_end,days_remaining,source,verified_at,stale,decision,last_inventory\r\n");
            foreach(var r in store.Warranties(tenant,DateOnly.FromDateTime(DateTime.Today),DateTimeOffset.UtcNow))
                csv.AppendLine(string.Join(',',new object?[]{r.Hostname,r.ServiceTag,r.Status,r.EndDate,r.DaysRemaining,r.Source,r.VerifiedAt,r.Stale,r.Decision,r.LastSeen}.Select(SoftwareExports.CsvCell)));
            return Download(csv.ToString(),"DMT-warranties.csv");
        });
        app.MapGet("/api/warranty-tags.csv", () => Download("ServiceTag\r\n" + string.Concat(store.Warranties(tenant,DateOnly.FromDateTime(DateTime.Today),DateTimeOffset.UtcNow)
            .Select(r=>r.ServiceTag).Where(t=>!string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).Select(t=>SoftwareExports.CsvCell(t)+"\r\n")),"DMT-Dell-ServiceTags.csv"));
        // Only the authenticated installed control host may change administrative coverage data.
        // Development previews and the inventory host are read-only.
        if (!installed || !control) return;
        var group = app.MapGroup("/api/admin/warranties").RequireAuthorization();
        group.AddEndpointFilter(async (context,next) =>
        {
            var http=context.HttpContext;
            if (http.Request.ContentLength > 1024*1024) return Results.StatusCode(413);
            var size=http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if(size is {IsReadOnly:false})size.MaxRequestBodySize=1024*1024;
            try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
            catch(AntiforgeryValidationException){return Results.BadRequest();}
            try { return await next(context); }
            catch(InvalidDataException e){return Results.BadRequest(new{error=e.Message});}
            catch(System.Text.Json.JsonException){return Results.BadRequest(new{error="invalid_json"});}
        });
        group.MapPost("/observations", async (HttpContext context) =>
        {
            var changes=await context.Request.ReadFromJsonAsync<WarrantyChange[]>();
            if(changes is null)return Results.BadRequest();
            store.SaveWarranties(tenant,changes,DateTimeOffset.UtcNow);return Results.Ok(new{accepted=changes.Length});
        });
        group.MapPost("/decision", async (HttpContext context) =>
        {
            var change=await context.Request.ReadFromJsonAsync<DecisionChange>();
            if(change is null)return Results.BadRequest();
            store.SetWarrantyDecision(tenant,change.AssetId,change.Decision,DateTimeOffset.UtcNow);return Results.Ok();
        });
    }
    private static IResult Download(string csv,string name) => Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(),"text/csv; charset=utf-8",name);
}
