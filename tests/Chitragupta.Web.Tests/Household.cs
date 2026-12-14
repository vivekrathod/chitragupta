using System.Net;
using System.Net.Http.Json;
using Chitragupta.Contracts;

namespace Chitragupta.Web.Tests;

/// <summary>A made-up household, and an API that answers with it and keeps what was sent.</summary>
internal sealed class Household : HttpMessageHandler
{
    public static readonly DateOnly Today = new(2026, 3, 10);

    public List<CardPeriodsDto> Cards { get; } = [];

    public List<BalanceDto> Balances { get; } = [];

    public List<FiveTwentyFourDto> People { get; } = [];

    public List<string> Sent { get; } = [];

    /// <summary>Two people, four cards, one of them with nothing to track.</summary>
    public static Household Sample()
    {
        var home = new Household();
        home.Add("Alex", "Travel Card", "1111",
            Period("Hotel credit", 5, 100m, notes: "Book on the portal"),
            Period("Airline fee credit", 290, 200m, basis: "calendar year, Jan–Dec"),
            Period("Lounge passes", 12, 0m));
        home.Add("Blair", "Dining Card", "2222",
            Period("Dining credit", 2, 10m, used: 10m),
            Period("Cafe credit", 3, 20m, used: 5m));
        home.Add("Alex", "Everyday Card", "3333", Period("Streaming credit", 25, 7m));
        home.Add("Blair", "Plain Card", "4444");
        home.Balances.Add(Balance("Alex", "Sky Miles", 10));
        home.Balances.Add(Balance("Blair", "Rail Points", 200));
        home.Balances.Add(Balance("Blair", "Forever Points", null));
        home.People.Add(new FiveTwentyFourDto(Guid.NewGuid(), "Alex", 5, false, 0, Today.AddDays(30), Today.AddDays(30), [], [], []));
        home.People.Add(new FiveTwentyFourDto(Guid.NewGuid(), "Blair", 2, true, 3, null, null, [], [], []));
        return home;
    }

    public CardPeriodsDto Add(string person, string product, string lastFour, params PeriodDto[] periods)
    {
        var card = new CardDto(Guid.NewGuid(), Guid.NewGuid(), person, product, product, lastFour, Today.AddYears(-1), null, 3, 1,
            95m, Today.AddDays(100), null, [], periods.Length > 0);
        var group = new CardPeriodsDto(card, [.. periods.Select(period => period with { CardId = card.Id, CardName = product, PersonName = person })]);
        Cards.Add(group);
        return group;
    }

    public static PeriodDto Period(string name, int daysLeft, decimal amount, decimal used = 0m, string? notes = null, string? basis = null) =>
        new(Guid.NewGuid(), Guid.Empty, "", "", $"test:{name.ToLowerInvariant().Replace(' ', '-')}", name, notes, true, Today.AddDays(-20), Today.AddDays(daysLeft),
            amount, used, amount - used, used == 0m ? "Unused" : used < amount ? "PartlyUsed" : "Used", daysLeft, amount > 0m, used > 0m, basis);

    public static BalanceDto Balance(string person, string program, int? daysUntilExpiry) =>
        new(Guid.NewGuid(), person, program, 1000, DateTimeOffset.UnixEpoch, 1, "Manual",
            daysUntilExpiry is { } days ? Today.AddDays(days) : null, daysUntilExpiry, daysUntilExpiry <= 90);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.PathAndQuery;
        if (request.Method != HttpMethod.Get)
        {
            Sent.Add($"{request.Method} {path}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }

        object body = path switch
        {
            "/api/this-period" => Cards,
            "/api/balances" => new BalancesDto(Balances, []),
            "/api/five24" => new FiveTwentyFourReportDto(Today, ["A caveat."], People),
            "/api/summary" => new SummaryDto(4, 0, 0, 0),
            _ => throw new InvalidOperationException($"Unexpected request: {path}"),
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType()) });
    }
}
