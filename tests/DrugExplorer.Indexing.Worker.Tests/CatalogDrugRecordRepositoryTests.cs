using System.Net;
using System.Net.Http.Json;
using DrugExplorer.Contracts.DrugCatalog;
using DrugExplorer.Indexing.Shared;

namespace DrugExplorer.Indexing.Worker.Tests;

[TestClass]
public sealed class CatalogDrugRecordRepositoryTests
{
    [TestMethod]
    public async Task GetPageAsync_RequestsTheCatalogPageAndMapsIndexingFields()
    {
        var handler = new StubHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://catalog/") };
        var repository = new CatalogDrugRecordRepository(client);

        var page = await repository.GetPageAsync(20, 50, CancellationToken.None);

        Assert.AreEqual("/internal/drugs?skip=20&take=50", handler.RequestUri?.PathAndQuery);
        Assert.HasCount(1, page);
        Assert.AreEqual("aspirin", page[0].GenericName);
        Assert.AreEqual("Pain relief", page[0].Purpose);
    }

    [TestMethod]
    public async Task GetByDrugKeyAsyncRequestsTheTargetedCatalogRecords()
    {
        var handler = new StubHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://catalog/") };
        var repository = new CatalogDrugRecordRepository(client);

        var drugs = await repository.GetByDrugKeyAsync("aspirin|example", CancellationToken.None);

        Assert.AreEqual("/internal/drugs/by-key?drugKey=aspirin%7Cexample", handler.RequestUri?.PathAndQuery);
        Assert.HasCount(1, drugs);
        Assert.AreEqual("Pain relief", drugs[0].Purpose);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            var response = new DrugCatalogPage(
            [
                new DrugCatalogRecord(
                    Guid.Parse("00000000-0000-0000-0000-000000000001"),
                    "aspirin",
                    "Example",
                    "Pain relief",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null)
            ]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(response)
            });
        }
    }
}
