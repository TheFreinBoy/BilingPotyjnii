// Генератор навантаження для вимірювання NFR-P-1, NFR-P-2, NFR-P-4 (лише локально, не проти продакшену).
// Використання:
//   dotnet run -c Release --project tools/LoadTest -- ttfb    <baseUrl> <phone> <password> [n=200]
//   dotnet run -c Release --project tools/LoadTest -- weight  <baseUrl> <phone> <password>
//   dotnet run -c Release --project tools/LoadTest -- rating  <baseUrl> <apiKey> <phone> [n=1000] [parallel=50] [kind=0 (Data)]
//   dotnet run -c Release --project tools/LoadTest -- load    <baseUrl> <phone> <password> <users> [seconds=30]
//   dotnet run -c Release --project tools/LoadTest -- sessions <baseUrl> <phone> <password> <users=10000> [seconds=60] [thinkMs=10000]
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

var mode = args.ElementAtOrDefault(0) ?? "";
var baseUrl = (args.ElementAtOrDefault(1) ?? "http://localhost:5501").TrimEnd('/');

switch (mode)
{
    case "ttfb": await Ttfb(args[2], args[3], Int(args, 4, 200)); break;
    case "weight": await Weight(args[2], args[3]); break;
    case "rating": await Rating(args[2], args[3], Int(args, 4, 1000), Int(args, 5, 50), Int(args, 6, 0)); break;
    case "load": await Load(args[2], args[3], Int(args, 4, 500), Int(args, 5, 30)); break;
    case "sessions": await Sessions(args[2], args[3], Int(args, 4, 10_000), Int(args, 5, 60), Int(args, 6, 10_000)); break;
    default: Console.WriteLine("modes: ttfb | weight | rating | load"); return 1;
}
return 0;

static int Int(string[] a, int i, int d) => a.Length > i && int.TryParse(a[i], out var v) ? v : d;

HttpClient NewClient(CookieContainer jar, bool decompress = true) => new(new SocketsHttpHandler
{
    CookieContainer = jar, UseCookies = true, AllowAutoRedirect = false,
    AutomaticDecompression = decompress ? DecompressionMethods.All : DecompressionMethods.None,
    MaxConnectionsPerServer = 10_000, PooledConnectionLifetime = TimeSpan.FromMinutes(10),
}) { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(60) };

async Task<HttpClient> Login(string phone, string password, bool decompress = true, CookieContainer? jarIn = null)
{
    var jar = jarIn ?? new CookieContainer();
    var http = NewClient(jar, decompress);
    var page = await http.GetStringAsync("/Account/Login");
    var token = Regex.Match(page, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
    if (token == "") token = Regex.Match(page, "__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    var form = new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["Login"] = phone, ["Password"] = password, ["__RequestVerificationToken"] = token,
    });
    var res = await http.PostAsync("/Account/Login", form);
    if (res.StatusCode != HttpStatusCode.Redirect && res.StatusCode != HttpStatusCode.Found)
        throw new InvalidOperationException($"login failed: {(int)res.StatusCode}");
    var check = await http.GetAsync("/Cabinet");
    if (check.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"cabinet: {(int)check.StatusCode}");
    return http;
}

static string Pct(List<double> xs)
{
    xs.Sort();
    double P(double p) => xs[Math.Clamp((int)Math.Ceiling(p * xs.Count) - 1, 0, xs.Count - 1)];
    return $"n={xs.Count} min={xs[0]:F1} p50={P(.50):F1} p95={P(.95):F1} p99={P(.99):F1} max={xs[^1]:F1} ms";
}

async Task Ttfb(string phone, string password, int n)
{
    var http = await Login(phone, password);
    for (var i = 0; i < 20; i++) await http.GetAsync("/Cabinet"); // прогрів
    var ttfb = new List<double>(); var total = new List<double>();
    for (var i = 0; i < n; i++)
    {
        var sw = Stopwatch.StartNew();
        using var res = await http.GetAsync("/Cabinet", HttpCompletionOption.ResponseHeadersRead);
        ttfb.Add(sw.Elapsed.TotalMilliseconds);
        await res.Content.ReadAsByteArrayAsync();
        total.Add(sw.Elapsed.TotalMilliseconds);
    }
    Console.WriteLine($"TTFB  /Cabinet: {Pct(ttfb)}");
    Console.WriteLine($"Total /Cabinet: {Pct(total)}");
}

async Task Weight(string phone, string password)
{
    var raw = await Login(phone, password, decompress: false);
    raw.DefaultRequestHeaders.AcceptEncoding.ParseAdd("br, gzip");
    var html = await raw.GetAsync("/Cabinet");
    var htmlBytes = (await html.Content.ReadAsByteArrayAsync()).Length;
    var plain = await Login(phone, password);
    var text = await plain.GetStringAsync("/Cabinet");
    var assets = Regex.Matches(text, "(?:href|src)=\"(/[^\"]+\\.(?:css|js|svg)[^\"]*)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
    long sum = htmlBytes; long sumPlain = text.Length;
    Console.WriteLine($"{"resource",-60} {"wire",8} {"enc",6}");
    Console.WriteLine($"{"/Cabinet (HTML)",-60} {htmlBytes,8} {html.Content.Headers.ContentEncoding.FirstOrDefault() ?? "-",6}");
    foreach (var a in assets)
    {
        var r = await raw.GetAsync(a);
        var b = (await r.Content.ReadAsByteArrayAsync()).Length;
        var p = (await plain.GetByteArrayAsync(a)).Length;
        sum += b; sumPlain += p;
        Console.WriteLine($"{a,-60} {b,8} {r.Content.Headers.ContentEncoding.FirstOrDefault() ?? "-",6}");
    }
    Console.WriteLine($"TOTAL wire={sum} B ({sum / 1024.0:F1} KiB), uncompressed≈{sumPlain} B; at 10 Mbit/s ≈ {sum * 8 / 10_000_000.0 * 1000:F0} ms transfer");
}

async Task Rating(string apiKey, string phone, int n, int parallel, int kind)
{
    var http = NewClient(new CookieContainer());
    http.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
    async Task<double> One()
    {
        var sw = Stopwatch.StartNew();
        using var r = await http.PostAsJsonAsync("/api/rating/usage", new { phone, kind, amount = 1, details = "perf" });
        r.EnsureSuccessStatusCode();
        if (!(await r.Content.ReadAsStringAsync()).Contains("\"allowed\":true")) throw new InvalidOperationException("denied");
        await r.Content.ReadAsByteArrayAsync();
        return sw.Elapsed.TotalMilliseconds;
    }
    for (var i = 0; i < 20; i++) await One();
    var seq = new List<double>();
    for (var i = 0; i < n; i++) seq.Add(await One());
    Console.WriteLine($"rating sequential: {Pct(seq)}");
    var conc = new System.Collections.Concurrent.ConcurrentBag<double>();
    var total = Stopwatch.StartNew();
    var errors = 0;
    await Parallel.ForEachAsync(Enumerable.Range(0, n), new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (_, _) =>
    {
        try { conc.Add(await One()); } catch { Interlocked.Increment(ref errors); }
    });
    Console.WriteLine($"rating parallel={parallel}: {Pct(conc.ToList())}; throughput={n / total.Elapsed.TotalSeconds:F0} req/s; errors={errors}");
}

async Task Load(string phone, string password, int users, int seconds)
{
    // Віртуальні користувачі: кожен має власну сесію (cookie) та циклічно відкриває сторінки кабінету.
    Console.WriteLine($"logging in {users} virtual users…");
    var clients = new HttpClient[users];
    var login = Stopwatch.StartNew();
    await Parallel.ForEachAsync(Enumerable.Range(0, users), new ParallelOptions { MaxDegreeOfParallelism = 32 }, async (i, _) =>
        clients[i] = await Login(phone, password));
    Console.WriteLine($"logins done in {login.Elapsed.TotalSeconds:F1} s");
    string[] pages = ["/Cabinet", "/Cabinet/Balance", "/Cabinet/Usage", "/Cabinet/Tariffs"];
    var lat = new System.Collections.Concurrent.ConcurrentBag<double>();
    var errors = 0; var count = 0;
    var until = DateTime.UtcNow.AddSeconds(seconds);
    var sw = Stopwatch.StartNew();
    await Task.WhenAll(clients.Select((c, i) => Task.Run(async () =>
    {
        var k = i;
        while (DateTime.UtcNow < until)
        {
            var t = Stopwatch.StartNew();
            try
            {
                using var r = await c.GetAsync(pages[k++ % pages.Length]);
                await r.Content.ReadAsByteArrayAsync();
                if (r.StatusCode != HttpStatusCode.OK) Interlocked.Increment(ref errors);
            }
            catch { Interlocked.Increment(ref errors); }
            lat.Add(t.Elapsed.TotalMilliseconds);
            Interlocked.Increment(ref count);
        }
    })));
    Console.WriteLine($"users={users} duration={sw.Elapsed.TotalSeconds:F0}s requests={count} rps={count / sw.Elapsed.TotalSeconds:F0} errors={errors}");
    Console.WriteLine($"latency: {Pct(lat.ToList())}");
}

async Task Sessions(string phone, string password, int users, int seconds, int thinkMs)
{
    // NFR-P-4: N одночасних автентифікованих сесій з «часом на роздуми» між кліками (як у живих людей).
    // Автентифікація кабінету — stateless cookie, тож одна видана cookie копіюється в N окремих клієнтів
    // (кожен — власне TCP-з'єднання); bcrypt-вхід 10 000 разів поспіль вимірював би лише bcrypt.
    var seedJar = new CookieContainer();
    using var seed = await Login(phone, password, jarIn: seedJar);
    var cookieHeader = string.Join("; ", seedJar.GetCookies(new Uri(baseUrl)).Select(c => $"{c.Name}={c.Value}"));
    string[] pages = ["/Cabinet", "/Cabinet/Balance", "/Cabinet/Usage", "/Cabinet/Tariffs"];
    var lat = new System.Collections.Concurrent.ConcurrentBag<double>();
    var errors = 0; var count = 0; var active = 0; var peak = 0;
    var until = DateTime.UtcNow.AddSeconds(seconds);
    var sw = Stopwatch.StartNew();
    var rnd = new Random(42);
    var offsets = Enumerable.Range(0, users).Select(_ => rnd.Next(thinkMs)).ToArray(); // рівномірний старт
    await Task.WhenAll(Enumerable.Range(0, users).Select(i => Task.Run(async () =>
    {
        using var c = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
        { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.Add("Cookie", cookieHeader);
        await Task.Delay(offsets[i]);
        var k = i;
        while (DateTime.UtcNow < until)
        {
            var a = Interlocked.Increment(ref active); if (a > peak) Interlocked.Exchange(ref peak, a);
            var t = Stopwatch.StartNew();
            try
            {
                using var r = await c.GetAsync(pages[k++ % pages.Length]);
                await r.Content.ReadAsByteArrayAsync();
                if (r.StatusCode != HttpStatusCode.OK) Interlocked.Increment(ref errors);
            }
            catch { Interlocked.Increment(ref errors); }
            Interlocked.Decrement(ref active);
            lat.Add(t.Elapsed.TotalMilliseconds);
            Interlocked.Increment(ref count);
            await Task.Delay(thinkMs);
        }
    })));
    Console.WriteLine($"sessions={users} think={thinkMs}ms duration={sw.Elapsed.TotalSeconds:F0}s requests={count} rps={count / sw.Elapsed.TotalSeconds:F0} errors={errors} peakInFlight={peak}");
    Console.WriteLine($"latency: {Pct(lat.ToList())}");
}
