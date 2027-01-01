using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HrSystem.SeedScenario;

/// <summary>A signed-in user of the scenario.</summary>
public sealed class Session
{
    public required string Key { get; init; }
    public required string Username { get; set; }
    public required string Password { get; set; }
    public string Role { get; set; } = "";
    public string Token { get; set; } = "";
    public Guid UserId { get; set; }
    public Guid? EmployeeId { get; set; }
    public Guid? BranchId { get; set; }
    public string State { get; set; } = "";
    public string Sees { get; set; } = "";
}

/// <summary>A call the scenario needs failed. The seed stops: a failing endpoint is a bug, not something to go around.</summary>
public sealed class SeedFailure(string message) : Exception(message);

public sealed record ApiResult(int Status, JsonNode? Json, byte[] Bytes, string ContentType)
{
    /// <summary>The envelope's data, or the body when there is no envelope.</summary>
    public JsonNode? Data => Json is JsonObject o && o.ContainsKey("data") ? o["data"] : Json;
}

/// <summary>HTTP to the in-process API, as the web and the mobile app call it.</summary>
public sealed class Api(SeedHost host, TextWriter log)
{
    private readonly HttpClient _http = host.CreateClient();
    public int Calls { get; private set; }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ApiResult> SendAsync(HttpMethod method, string path, Session? as_, HttpContent? content = null,
        IDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, "/api/" + path.TrimStart('/')) { Content = content };
        if (as_ is not null && as_.Token.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", as_.Token);
        foreach (var (k, v) in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(k, v);
        using var response = await _http.SendAsync(request);
        Calls++;
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        JsonNode? json = null;
        if (type.Contains("json") && bytes.Length > 0)
        {
            try { json = JsonNode.Parse(bytes); } catch (JsonException) { }
        }
        log.WriteLine($"{host.Clock.UtcNow:u} {method} {path} {(as_ is null ? "anon" : as_.Key)} -> {(int)response.StatusCode}");
        return new ApiResult((int)response.StatusCode, json, bytes, type);
    }

    public static HttpContent Body(object body) =>
        new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");

    /// <summary>multipart/form-data from flat keys (the API binds "Section.Field" and "List[0].Field").</summary>
    public static HttpContent Form(IEnumerable<KeyValuePair<string, object?>> fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in fields)
        {
            switch (value)
            {
                case null: break;
                case FilePart f:
                    var file = new ByteArrayContent(f.Bytes);
                    file.Headers.ContentType = new MediaTypeHeaderValue(f.ContentType);
                    form.Add(file, key, f.FileName);
                    break;
                case bool b: form.Add(new StringContent(b ? "true" : "false"), key); break;
                case DateOnly d: form.Add(new StringContent(d.ToString("yyyy-MM-dd")), key); break;
                case DateTime dt: form.Add(new StringContent(dt.ToString("yyyy-MM-ddTHH:mm:ss")), key); break;
                case decimal m: form.Add(new StringContent(m.ToString(System.Globalization.CultureInfo.InvariantCulture)), key); break;
                case double x: form.Add(new StringContent(x.ToString(System.Globalization.CultureInfo.InvariantCulture)), key); break;
                default: form.Add(new StringContent(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? ""), key); break;
            }
        }
        return form;
    }

    public async Task<JsonNode?> MustAsync(HttpMethod method, string path, Session? as_, HttpContent? content, string what,
        IDictionary<string, string>? headers = null, params int[] ok)
    {
        var r = await SendAsync(method, path, as_, content, headers);
        var accepted = ok.Length == 0 ? r.Status is >= 200 and < 300 : ok.Contains(r.Status);
        if (!accepted)
        {
            var text = r.Json?.ToJsonString() ?? Encoding.UTF8.GetString(r.Bytes.Take(2000).ToArray());
            throw new SeedFailure($"{what}: {method} /api/{path} as {as_?.Key ?? "anonymous"} -> {r.Status}\n{text}");
        }
        return r.Data;
    }

    public Task<JsonNode?> GetAsync(string path, Session as_, string what) => MustAsync(HttpMethod.Get, path, as_, null, what);
    public Task<JsonNode?> PostAsync(string path, Session as_, object body, string what) => MustAsync(HttpMethod.Post, path, as_, Body(body), what);
    public Task<JsonNode?> PutAsync(string path, Session as_, object body, string what) => MustAsync(HttpMethod.Put, path, as_, Body(body), what);
    public Task<JsonNode?> PostFormAsync(string path, Session as_, Dictionary<string, object?> form, string what) => MustAsync(HttpMethod.Post, path, as_, Form(form), what);

    /// <summary>Signs in through /api/Auth/login, like the login screen.</summary>
    public async Task<JsonNode> LoginAsync(Session s)
    {
        var r = await SendAsync(HttpMethod.Post, "Auth/login", null, Body(new { username = s.Username, password = s.Password }));
        if (r.Status != 200)
            throw new SeedFailure($"login {s.Key} ({s.Username}) -> {r.Status} {r.Json?.ToJsonString()}");
        var d = r.Data!;
        s.Token = d["accessToken"]!.GetValue<string>();
        s.UserId = Guid.Parse(d["userId"]!.GetValue<string>());
        if (d["employeeId"]?.GetValue<string>() is { } e && Guid.TryParse(e, out var eid)) s.EmployeeId = eid;
        if (d["branchId"]?.GetValue<string>() is { } b && Guid.TryParse(b, out var bid)) s.BranchId = bid;
        return d;
    }
}

public sealed record FilePart(byte[] Bytes, string FileName, string ContentType)
{
    /// <summary>A tiny valid PDF, so upload validation (extension and signature) sees a real file.</summary>
    public static FilePart Pdf(string name) => new(Encoding.ASCII.GetBytes(
        "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj 2 0 obj<</Type/Pages/Kids[]/Count 0>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n"),
        name, "application/pdf");
}
