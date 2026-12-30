using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>
/// HTTP clients for the test server, authenticated as a <see cref="TestUser"/> through the real login endpoint.
/// Tokens are cached per user for the lifetime of the factory.
/// </summary>
public sealed class ApiClient
{
    private readonly HrApiFactory _factory;
    private readonly ConcurrentDictionary<Guid, string> _tokens = new();

    public ApiClient(HrApiFactory factory) => _factory = factory;

    public HttpClient Anonymous() => _factory.CreateClient();

    public async Task<HttpClient> AsAsync(TestUser user, Guid? selectedOrganizationId = null)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await TokenAsync(user));
        if (selectedOrganizationId.HasValue)
        {
            client.DefaultRequestHeaders.Add(
                CurrentUser.SelectedOrganizationHeaderName, selectedOrganizationId.Value.ToString());
        }

        return client;
    }

    public async Task<string> TokenAsync(TestUser user)
    {
        if (_tokens.TryGetValue(user.UserId, out var cached))
        {
            return cached;
        }

        var login = await LoginAsync(user.Username, user.Password);
        if (!login.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Login failed for {user.Username}: {(int)login.StatusCode} {await login.Content.ReadAsStringAsync()}");
        }

        using var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        var token = doc.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;
        _tokens[user.UserId] = token;
        return token;
    }

    public Task<HttpResponseMessage> LoginAsync(string username, string password) =>
        _factory.CreateClient().PostAsJsonAsync("/api/Auth/login", new { username, password });
}
