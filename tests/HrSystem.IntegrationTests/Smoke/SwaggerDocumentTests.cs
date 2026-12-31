using System.Net;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;

namespace HrSystem.IntegrationTests.Smoke;

/// <summary>
/// The OpenAPI document still generates (two request/response types with the same name would break it) and lists
/// the EmployeeRequests routes that are now served by three controllers.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SwaggerDocumentTests
{
    private readonly SqlServerFixture _sql;

    public SwaggerDocumentTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Swagger_Document_Generates_With_The_Request_Routes()
    {
        var shared = await _sql.WorldAsync();
        var response = await shared.Factory.CreateClient().GetAsync("swagger/v1/swagger.json");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body.Length > 2000 ? body[..2000] : body);

        body.Should().Contain("/api/EmployeeRequests/{requestId}/approval")
            .And.Contain("/api/EmployeeRequests/vacation")
            .And.Contain("/api/EmployeeRequests/{requestId}/training-completion")
            .And.Contain("/api/EmployeeRequests/overview");
    }
}
