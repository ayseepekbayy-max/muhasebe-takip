using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MuhasebeTakip2.App.Data;
using MuhasebeTakip2.App.Models;
using MuhasebeTakip2.App.Pages;
using MuhasebeTakip2.App.Services;
using System.Text.Json;
using System.Text.RegularExpressions;

var presenceOnly = args is ["--presence-only"];
if (args.Length != 0 && !presenceOnly) throw new ArgumentException("Unknown test option.");

var root = Path.Combine(Path.GetTempPath(), "private-photo-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
await using var lab = await TemporaryPostgres.StartAsync();
await lab.InitializeAsync();
var options = lab.Options;
PrivateMediaStore Store(AppDbContext db, DateTime? created=null) => new(db, created.HasValue ? new FixtureClock(created.Value) : TimeProvider.System, new TestOptions());
var access = new PrivateAccessService(new ConfigurationBuilder().Build(), new PrivateLoginAttemptLimiter(TimeProvider.System));
var presenceClock = new PresenceClock();
var presenceTracker = new PrivatePresenceTracker(presenceClock);
int assertions = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); assertions++; }
PanelModel Panel(AppDbContext db, string? person = "2") {
    var http = new DefaultHttpContext { Session = new TestSession() };
    if (person != null) { http.Session.SetString("PrivateMode", "1"); http.Session.SetString("PrivatePerson", person); http.Session.SetString("PrivatePersonName", "Test"); }
    return new PanelModel(access, db, Store(db), presenceTracker) { PageContext = new PageContext { HttpContext = http } };
}
byte[] jpeg = Enumerable.Repeat((byte)0, 40).ToArray();
jpeg[0]=255; jpeg[1]=216; jpeg[2]=255; jpeg[^2]=255; jpeg[^1]=217;
IFormFile Upload() => new FormFile(new MemoryStream(jpeg), 0, jpeg.Length, "file", "photo.jpg");
async Task<PrivateMessage> Photo(AppDbContext db, int? hours, DateTime? created = null) {
    var m = new PrivateMessage { SenderPerson=1, SenderName="Test", Kind=PrivateMessageKind.ViewOncePhoto, PhotoViewHours=hours };
    await Store(db,created).SaveAsync(m,jpeg,default); db.ChangeTracker.Clear(); return m;
}
async Task CheckPresenceAsync(AppDbContext db)
{
    var tab = Guid.NewGuid();
    var secondTab = Guid.NewGuid();
    var device = Guid.NewGuid();
    long EventTime() => presenceClock.Now.ToUnixTimeMilliseconds();
    Task<IActionResult> Send(Guid id, long sequence, bool visible) =>
        Panel(db, "2").OnPostPresenceAsync(id, sequence, visible, EventTime());
    async Task<JsonElement> Poll(string viewer)
    {
        var result = (JsonResult)await Panel(db, viewer).OnGetMessagesAsync();
        return JsonSerializer.SerializeToElement(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("presence");
    }

    Check(await Panel(db, null).OnPostPresenceAsync(tab, 1, true, EventTime()) is UnauthorizedResult, "Presence requires chat session");
    Check(await Send(tab, 1, true) is NoContentResult && presenceTracker.Read(2).Online, "Open is immediately online");
    await Send(secondTab, 1, true);
    await Send(device, 1, true);
    await Send(tab, 2, false);
    await Send(secondTab, 2, false);
    Check(presenceTracker.Read(2).Online, "Leaving tabs does not disconnect another device");
    await Send(tab, 3, true);
    await Send(tab, 2, false);
    await Send(device, 2, false);
    Check(presenceTracker.Read(2).Online, "Delayed hide cannot override a newer show");
    presenceClock.Now += TimeSpan.FromSeconds(1);
    var closedAt = presenceClock.Now.UtcDateTime;
    await Send(tab, 4, false);
    await Send(tab, 3, true);
    Check(!presenceTracker.Read(2).Online, "Delayed heartbeat cannot override a close");
    Check((await db.PrivatePresences.SingleAsync(p => p.PersonNumber == 2)).LastSeenAtUtc == closedAt, "Last close persists the exit time");
    db.ChangeTracker.Clear();

    presenceClock.Now += TimeSpan.FromSeconds(1);
    var lastHeartbeat = presenceClock.Now.UtcDateTime;
    await Send(tab, 5, true);
    var oldEventTime = EventTime();
    presenceClock.Now += TimeSpan.FromSeconds(7);
    Check(presenceTracker.Read(2).Online, "Lease survives seven seconds");
    presenceClock.Now += TimeSpan.FromSeconds(1);
    await Panel(db, "2").OnPostPresenceAsync(Guid.NewGuid(), 1, true, oldEventTime);
    var offline = (await Poll("1")).GetProperty("peer");
    Check(!offline.GetProperty("online").GetBoolean() && offline.GetProperty("lastSeenAtUtc").GetDateTime() == lastHeartbeat,
        "Eight-second timeout uses last heartbeat and rejects stale first requests");
    Check((await db.PrivatePresences.AsNoTracking().SingleAsync(p => p.PersonNumber == 2)).LastSeenAtUtc == lastHeartbeat,
        "Polling persists timeout once detected");

    var viewerTab = Guid.NewGuid();
    await Panel(db, "1").OnPostPresenceAsync(viewerTab, 1, true, EventTime());
    await Send(tab, 6, true);
    await Panel(db, "1").OnPostTypingAsync(true);
    await Panel(db, "2").OnPostTypingAsync(true);
    foreach (var (first, second) in new[] { (true, true), (true, false), (false, true), (false, false), (true, true) })
    {
        await Panel(db, "1").OnPostSettingsAsync(first);
        await Panel(db, "2").OnPostSettingsAsync(second);
        foreach (var viewer in new[] { "1", "2" })
        {
            var payload = await Poll(viewer);
            var page = Panel(db, viewer);
            Check(await page.OnGetAsync() is PageResult && (page.OtherPresence is not null) == (first && second),
                $"Razor model privacy {first}/{second}, viewer {viewer}");
            Check(payload.TryGetProperty("peer", out var peer) == (first && second),
                $"JSON privacy {first}/{second}, viewer {viewer}");
            if (first && second)
                Check(peer.GetProperty("online").GetBoolean(), "Visible peers are online");
            Check(payload.GetProperty("otherTyping").GetBoolean() && page.OtherTypingRemainingMs > 0,
                "Typing survives privacy changes");
        }
    }
}

async Task CheckPresenceHttpAsync(AppDbContext db)
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "test-keys")));
    builder.Services.AddRazorPages().AddApplicationPart(typeof(PanelModel).Assembly);
    builder.Services.AddSingleton(access);
    builder.Services.AddScoped(sp => Store(sp.GetRequiredService<AppDbContext>()));
    builder.Services.AddSingleton(presenceTracker);
    builder.Services.AddScoped(_ => new AppDbContext(options));
    await using var app = builder.Build();
    app.Use(async (http, next) =>
    {
        http.Session = new TestSession();
        if (http.Request.Headers["X-Test-Viewer"] == "1")
        {
            http.Session.SetString("PrivateMode", "1");
            http.Session.SetString("PrivatePerson", "1");
        }
        await next(http);
    });
    app.MapRazorPages();
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    client.DefaultRequestHeaders.Add("X-Test-Viewer", "1");
    var visibleTag = await ReadStatusTag();
    Check(visibleTag.Contains("data-online=\"true\""), "Rendered HTML shows a permitted online state");
    presenceClock.Now += TimeSpan.FromSeconds(8);
    Check(Regex.IsMatch(await ReadStatusTag(), "data-at=\"[^\"]+\""), "Rendered HTML shows a permitted offline timestamp");
    await Panel(db, "2").OnPostSettingsAsync(false);
    var hiddenTag = await ReadStatusTag();
    Check(!hiddenTag.Contains("data-online=\"true\"") && !Regex.IsMatch(hiddenTag, "data-at=\"[^\"]+\""),
        "Rendered HTML omits hidden status and timestamp");

    var fields = new Dictionary<string, string>
    {
        ["tabId"] = Guid.NewGuid().ToString(),
        ["sequence"] = "1",
        ["visible"] = "false",
        ["eventTimeMs"] = presenceClock.Now.ToUnixTimeMilliseconds().ToString()
    };
    using var body = new FormUrlEncodedContent(fields);
    using var response = await client.PostAsync("/Panel?handler=Presence", body);
    Check(response.StatusCode == System.Net.HttpStatusCode.BadRequest, "HTTP exit without antiforgery token is rejected");
    var formHtml = await client.GetStringAsync("/Panel");
    var token = Regex.Match(formHtml, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
    Check(token.Success, "Panel renders the HTTP antiforgery token");
    fields["__RequestVerificationToken"] = token.Groups[1].Value;
    using var authenticatedBody = new MultipartFormDataContent();
    foreach (var (name, value) in fields)
        authenticatedBody.Add(new StringContent(value), name);
    using var authenticatedResponse = await client.PostAsync("/Panel?handler=Presence", authenticatedBody);
    Check(authenticatedResponse.StatusCode == System.Net.HttpStatusCode.NoContent,
        "Session and matching antiforgery token allow the multipart exit");

    async Task<string> ReadStatusTag()
    {
        var html = await client.GetStringAsync("/Panel");
        var status = Regex.Match(html, "<p id=\"last-seen\"[^>]*>");
        Check(status.Success, "Rendered chat status element exists");
        return status.Value;
    }
}
try {
    await using var db = new AppDbContext(options);
    if (presenceOnly)
    {
        await CheckPresenceAsync(db);
        await CheckPresenceHttpAsync(db);
        Console.WriteLine($"PASS: {assertions} presence assertions (isolated PostgreSQL and local HTTP).");
        return;
    }


    // Validate production provider SQL and migration metadata without a live database.
    await using (var pg = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=design;Username=design").Options)) {
        Check(!pg.Database.HasPendingModelChanges(), "PostgreSQL migration snapshot matches model");
        var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(pg);
        var script = migrator.GenerateScript("20260923135801_AddPrivateMessageReplies", "20261016090000_AddTimedPrivatePhotos");
        Check(script.Contains("ADD \"PhotoViewHours\"") && script.Contains("ADD \"PhotoAccessExpiresAtUtc\""), "Additive production migration SQL");
        var sql = pg.PrivateMessages.Select(m => m.PhotoAccessExpiresAtUtc ?? DateTime.UtcNow.AddHours(m.PhotoViewHours!.Value)).ToQueryString();
        Check(sql.Contains("interval"), "PostgreSQL deadline expression translation");
    }
    foreach (int? hours in new int?[] { null, 1, 3, 5 }) {
        var sender = Panel(db, "1");
        Check(await sender.OnPostMediaAsync(Upload(), "photo", null, null, hours) is JsonResult, "Photo upload");
        var m = await db.PrivateMessages.AsNoTracking().OrderByDescending(m=>m.Id).FirstAsync();
        Check(m.PhotoViewHours == hours && m.ViewedAtUtc == null && m.PhotoAccessExpiresAtUtc == null, "No timer on upload");
        Check(await sender.OnPostPhotoAsync(m.Id) is ObjectResult { StatusCode:410 }, "Sender denied");
        Check(await Panel(db, null).OnPostPhotoAsync(m.Id) is UnauthorizedResult, "Session required");
        var receiver = Panel(db);
        Check(await receiver.OnPostPhotoAsync(m.Id) is FileContentResult, "First open");
        var opened = await db.PrivateMessages.AsNoTracking().SingleAsync(x=>x.Id==m.Id);
        Check(opened.ViewedAtUtc != null, "First view persisted");
        if (hours == null) {
            Check(opened.MediaKey == null, "View once removes source");
            Check(await receiver.OnPostPhotoAsync(m.Id) is ObjectResult { StatusCode:410 }, "View once replay denied");
        } else {
            Check(Math.Abs((opened.PhotoAccessExpiresAtUtc!.Value-opened.ViewedAtUtc!.Value).TotalHours-hours.Value)<0.00001, "Exact selected duration");
            Check(await receiver.OnPostPhotoAsync(m.Id) is FileContentResult, "Timed replay");
            var replay = await db.PrivateMessages.AsNoTracking().SingleAsync(x=>x.Id==m.Id);
            Check(replay.ViewedAtUtc==opened.ViewedAtUtc && replay.PhotoAccessExpiresAtUtc==opened.PhotoAccessExpiresAtUtc, "Replay does not extend deadline");
            Check(double.Parse(receiver.Response.Headers["X-Photo-Remaining-Ms"]!, System.Globalization.CultureInfo.InvariantCulture)>0, "Server remaining time");
            await db.PrivateMessages.Where(x=>x.Id==m.Id).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.PhotoAccessExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1)));
            Check(await receiver.OnPostPhotoAsync(m.Id) is ObjectResult { StatusCode:410 }, "Expiry denied");
        }
    }
    foreach (int? hours in new int?[]{null,1,3,5}) {
        var old = await Photo(db,hours,DateTime.UtcNow.AddHours(-25));
        Check(await Panel(db).OnPostPhotoAsync(old.Id) is ObjectResult { StatusCode:410 }, "Unopened 24 hour expiry");
    }
    Check(await Panel(db,"1").OnPostMediaAsync(Upload(),"photo",null,null,2) is BadRequestObjectResult,"Invalid duration rejected");
    var activeOld=await Photo(db,5);
    Check(await Panel(db).OnPostPhotoAsync(activeOld.Id) is FileContentResult,"Open timed before aging");
    await db.PrivateMessages.Where(x=>x.Id==activeOld.Id).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.CreatedAtUtc,DateTime.UtcNow.AddHours(-25)));
    Check(await Panel(db).OnPostPhotoAsync(activeOld.Id) is ObjectResult { StatusCode:410 },"Absolute 24 hour photo deadline overrides active timer");
    var hidden=await Photo(db,1);
    db.PrivateMessageHiddens.Add(new PrivateMessageHidden { PersonNumber=2, PrivateMessageId=hidden.Id, HiddenAtUtc=DateTime.UtcNow }); await db.SaveChangesAsync();
    Check(await Panel(db).OnPostPhotoAsync(hidden.Id) is ObjectResult { StatusCode:410 },"Hidden denied");
    var senderPanel=Panel(db,"1");
    Check(await senderPanel.OnPostSendAsync("Text still works",null) is JsonResult,"Text send");
    var text=await db.PrivateMessages.AsNoTracking().OrderByDescending(x=>x.Id).FirstAsync();
    Check(await Panel(db).OnPostSendAsync("Reply still works",text.Id) is JsonResult,"Reply send");
    Check(await db.PrivateMessages.AnyAsync(x=>x.ReplyToMessageId==text.Id && x.IsReply),"Reply relationship");
    Check(await Panel(db).OnGetMessagesAsync() is JsonResult,"Message polling");
    var audioBytes=new byte[64]; "OggS"u8.CopyTo(audioBytes); "OpusHead"u8.CopyTo(audioBytes.AsSpan(20));
    var audio=new PrivateMessage { SenderPerson=1,SenderName="Test",Kind=PrivateMessageKind.Audio,DurationSeconds=1 };
    await Store(db).SaveAsync(audio,audioBytes,default);
    Check(await Panel(db).OnGetAudioAsync(audio.Id) is FileContentResult,"Audio access");
    Check(await Panel(db,null).OnGetAudioAsync(audio.Id) is UnauthorizedResult,"Audio session protection");
    var concurrent=await Photo(db,3);
    async Task<IActionResult> OpenParallel() { await using var other=new AppDbContext(options);return await Panel(other).OnPostPhotoAsync(concurrent.Id); }
    var results=await Task.WhenAll(Task.Run(OpenParallel),Task.Run(OpenParallel));
    Check(results.All(x=>x is FileContentResult),"Concurrent timed opens");
    var concurrentOnce=await Photo(db,null);
    results=await Task.WhenAll(Task.Run(async()=>{await using var other=new AppDbContext(options);return await Panel(other).OnPostPhotoAsync(concurrentOnce.Id);}),Task.Run(async()=>{await using var other=new AppDbContext(options);return await Panel(other).OnPostPhotoAsync(concurrentOnce.Id);}));
    Check(results.Count(x=>x is FileContentResult)==1,"Concurrent once only one winner");
    await PrivateMediaCleanupService.CleanupAsync(db,Store(db),NullLogger.Instance,default);
    Check(!await db.PrivateMessages.AnyAsync(x=>x.PhotoAccessExpiresAtUtc<DateTime.UtcNow && x.MediaKey!=null),"Timed cleanup");
    Check(!await db.PrivateMessages.AnyAsync(x=>x.Kind==PrivateMessageKind.ViewOncePhoto && x.ViewedAtUtc==null && x.CreatedAtUtc<DateTime.UtcNow.AddHours(-24) && x.MediaKey!=null),"Unopened cleanup");
    Console.WriteLine($"PASS: {assertions} assertions (isolated PostgreSQL).");
} finally { Npgsql.NpgsqlConnection.ClearAllPools(); Directory.Delete(root,true); }

sealed class PresenceClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class TestSession : ISession {
    readonly Dictionary<string,byte[]> values=new();
    public bool IsAvailable=>true; public string Id=>"test"; public IEnumerable<string> Keys=>values.Keys;
    public void Clear()=>values.Clear(); public Task CommitAsync(CancellationToken t=default)=>Task.CompletedTask;
    public Task LoadAsync(CancellationToken t=default)=>Task.CompletedTask;
    public void Remove(string key)=>values.Remove(key);public void Set(string key,byte[] value)=>values[key]=value;
    public bool TryGetValue(string key,[System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? value)=>values.TryGetValue(key,out value);
}
sealed class TestEnvironment(string root) : IWebHostEnvironment {
    public string ApplicationName{get;set;}="Tests";public string EnvironmentName{get;set;}="Development";
    public string ContentRootPath{get;set;}=root;public string WebRootPath{get;set;}=Path.Combine(root,"wwwroot");
    public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
}

sealed class FixtureClock(DateTime at):TimeProvider {public override DateTimeOffset GetUtcNow()=>new(DateTime.SpecifyKind(at,DateTimeKind.Utc));}
sealed class TestOptions:IOptionsMonitor<PrivateMediaOptions> {
    readonly PrivateMediaOptions value=new(){MaxDatabaseBytes=10L*1024*1024*1024};
    public PrivateMediaOptions CurrentValue=>value;public PrivateMediaOptions Get(string? name)=>value;
    public IDisposable? OnChange(Action<PrivateMediaOptions,string?> listener)=>null;
}
