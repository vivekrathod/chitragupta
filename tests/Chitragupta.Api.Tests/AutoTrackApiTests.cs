using System.Net;
using System.Net.Http.Json;
using Chitragupta.Application.Feeds;
using Chitragupta.Application.Ports;
using Chitragupta.Contracts;
using Chitragupta.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Chitragupta.Api.Tests;

/// <summary>
/// A feed account that is a card becomes a card over HTTP, as the real service would show it: the
/// built-in catalog, a SQLite file in a temporary folder, and a feed that returns what a test set up.
/// </summary>
public sealed class AutoTrackApiTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("tracker-autotrack-tests-").FullName;
    private readonly StubFeed _feed = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public AutoTrackApiTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
            .UseSetting("Chitragupta:DataDirectory", _folder)
            .UseSetting("Chitragupta:TimeZone", "UTC")
            .UseSetting("Chitragupta:Catalog:RefreshDays", "0")
            .UseSetting("Chitragupta:SimpleFin:MinutesBetweenSyncs", "0")
            .ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<ITransactionFeed>(_feed))));
        _client = _factory.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is not worth failing a test over.
        }
    }

    [Fact]
    public async Task The_amex_business_platinum_appears_as_a_card_that_asks_whose_it_is()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var vivek = await PostAsync<PersonDto>("/api/people", new AddPersonRequest("Vivek"));
        var sukanya = await PostAsync<PersonDto>("/api/people", new AddPersonRequest("Sukanya"));
        _feed.Accounts =
        [
            new("American Express", "bp", "Business Platinum Card (1002)",
            [
                Txn("t0", today.AddDays(-25), -60m, "AMAZON MARKETPLACE"),
                Txn("t1", today.AddDays(-20), -895m, "ANNUAL MEMBERSHIP FEE"),
                Txn("t2", today, 120m, "CLEAR PLUS CREDIT"),
            ]),
            new("Chase Bank", "chk", "TOTAL CHECKING (7978)", [Txn("c1", today.AddDays(-3), 3000m, "PAYROLL")]),
        ];

        var sync = await PostAsync<SyncNowResponse>("/api/sync", new { });

        Assert.True(sync.Started);
        var card = Assert.Single(await GetAsync<List<CardDto>>("/api/cards"));
        Assert.Equal(("amex-business-platinum", "1002", true, null, CardDto.NoOwnerName), (card.ProductId, card.LastFour, card.NeedsOwner, card.PersonId, card.PersonName));
        Assert.Equal((today.AddDays(-25), true), (card.OpenedOn, card.OpenedOnEstimated));
        Assert.Equal((today.AddDays(-20).Month, today.AddDays(-20).Day), (card.AnniversaryMonth, card.AnniversaryDay));
        Assert.Equal(["American Express: Business Platinum Card (1002)"], card.LinkedAccounts);

        // Only the checking account waits, and the summary counts the new card for the badge.
        Assert.Equal(["TOTAL CHECKING (7978)"], (await GetAsync<List<NewAccountDto>>("/api/accounts/new")).Select(account => account.Name));
        Assert.Equal(1, (await GetAsync<SummaryDto>("/api/summary")).NewCards);

        // Its credit counted straight away, on a card nobody owns.
        var clear = Assert.Single(
            Assert.Single(await GetAsync<List<CardPeriodsDto>>("/api/this-period")).Periods,
            period => period.BenefitId == "amex-business-platinum:clear-plus-credit");
        Assert.Equal(120m, clear.Used);

        // Nobody's 5/24 count has it.
        var report = await GetAsync<FiveTwentyFourReportDto>("/api/five24");
        Assert.Equal(1, report.NeedsOwnerCount);
        Assert.All(report.People, person => Assert.Empty(person.Counting));

        // One tap names the owner; a date entered by hand ends the estimate; a second sync changes nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync($"/api/cards/{card.Id}/owner", new AssignOwnerRequest(Guid.NewGuid()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsJsonAsync($"/api/cards/{card.Id}/owner", new AssignOwnerRequest(sukanya.Id), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsJsonAsync($"/api/cards/{card.Id}/opened-on", new SetOpenedOnRequest(today.AddYears(-3)), Ct)).StatusCode);
        await PostAsync<SyncNowResponse>("/api/sync", new { });

        var settled = Assert.Single(await GetAsync<List<CardDto>>("/api/cards"));
        Assert.Equal((card.Id, sukanya.Id, "Sukanya", false, today.AddYears(-3)), (settled.Id, settled.PersonId, settled.PersonName, settled.OpenedOnEstimated, settled.OpenedOn));
        Assert.Equal(0, (await GetAsync<SummaryDto>("/api/summary")).NewCards);
        Assert.NotEqual(vivek.Id, settled.PersonId);
    }

    [Fact]
    public async Task A_date_can_be_confirmed_as_it_stands_and_a_bad_date_is_refused()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        _feed.Accounts = [new("Amex", "g", "Gold Card (1234)", [Txn("t1", today.AddDays(-5), -20m, "RESTAURANT")])];
        await PostAsync<SyncNowResponse>("/api/sync", new { });
        var card = Assert.Single(await GetAsync<List<CardDto>>("/api/cards"));

        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsync($"/api/cards/{card.Id}/confirm-opened", null, Ct)).StatusCode);
        var confirmed = Assert.Single(await GetAsync<List<CardDto>>("/api/cards"));
        Assert.Equal((today.AddDays(-5), false, true), (confirmed.OpenedOn, confirmed.OpenedOnEstimated, confirmed.NeedsOwner));

        var refused = await _client.PostAsJsonAsync($"/api/cards/{Guid.NewGuid()}/confirm-opened", new { }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    private static FeedTransaction Txn(string id, DateOnly on, decimal amount, string description) =>
        new(id, on, on, Money.FromDollars(amount), description, false, "{}");

    private async Task<T> GetAsync<T>(string url) => (await _client.GetFromJsonAsync<T>(url, Ct))!;

    private async Task<T> PostAsync<T>(string url, object body)
    {
        var response = await _client.PostAsJsonAsync(url, body, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private sealed class StubFeed : ITransactionFeed
    {
        public string Name => "simplefin";

        public bool IsConfigured => true;

        public IReadOnlyList<FeedAccountData> Accounts { get; set; } = [];

        public Task<FeedSnapshot> FetchAsync(DateRange window, CancellationToken cancellationToken) =>
            Task.FromResult(new FeedSnapshot(Accounts, []));
    }
}
