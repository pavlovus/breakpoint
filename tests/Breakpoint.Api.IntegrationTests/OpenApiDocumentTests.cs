using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>
/// The SPA's types are generated from <c>web/openapi/openapi.json</c> (ADR-060). This test keeps that file equal to what
/// the API describes, so a changed DTO can't reach the SPA unnoticed.
/// </summary>
public sealed class OpenApiDocumentTests(SqlServerFixture sql)
{
    private const string UpdateVariable = "UPDATE_OPENAPI";

    [Fact]
    public async Task The_committed_document_describes_the_api()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new ApiFactory(sql.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var document = await scope.ServiceProvider.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1").GetOpenApiDocumentAsync(ct);
        var current = (await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, ct)).ReplaceLineEndings("\n") + "\n";
        var path = CommittedPath();

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            await File.WriteAllTextAsync(path, current, ct);
        }

        var committed = (await File.ReadAllTextAsync(path, ct)).ReplaceLineEndings("\n");
        Assert.True(
            committed == current,
            $"The API changed: run this test with {UpdateVariable}=1, then `npm run generate:api` in web, and commit both files.");
    }

    private static string CommittedPath()
    {
        // Not [CallerFilePath]: CI builds replace source paths with "/_/".
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Breakpoint.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Breakpoint.slnx not found."), "web", "openapi", "openapi.json");
    }
}
