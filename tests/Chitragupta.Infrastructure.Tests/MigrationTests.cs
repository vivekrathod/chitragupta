using Chitragupta.Application.Ports;
using Chitragupta.Domain;
using Chitragupta.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Chitragupta.Infrastructure.Tests;

public sealed class MigrationTests : IDisposable
{
    private readonly TempFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _folder.Dispose();
    }

    [Fact]
    public async Task What_was_known_about_each_account_becomes_the_first_line_of_its_history()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddTracker(new TrackerOptions { DataDirectory = _folder.Path })
            .BuildServiceProvider();

        // A database as the version before left it: one row per account, the latest attempt only.
        await using (var db = await services.GetRequiredService<IDbContextFactory<TrackerDbContext>>().CreateDbContextAsync(Ct))
        {
            await db.GetService<IMigrator>().MigrateAsync("BalanceExpiryAndChecks", Ct);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "BalanceChecks" ("Account", "Owner", "Program", "Status", "Problem", "CheckedAt")
                VALUES ('alex-aa', 'alex', 'American AAdvantage', 'NeedsUser', 'the sign-in form came back', 1795800600000),
                       ('alex-united', 'alex', 'United MileagePlus', 'Ok', NULL, 1795801500000);
                """,
                Ct);
        }

        await services.MigrateTrackerDatabaseAsync(Ct);

        var checks = (await services.GetRequiredService<ITrackerStore>().GetBalanceChecksAsync(Ct)).OrderBy(check => check.Account).ToArray();
        Assert.Equal(
            [
                new BalanceCheck(
                    "alex-aa", "alex", "American AAdvantage", BalanceCheckStatus.NeedsUser, "the sign-in form came back",
                    DateTimeOffset.FromUnixTimeMilliseconds(1795800600000)),
                new BalanceCheck(
                    "alex-united", "alex", "United MileagePlus", BalanceCheckStatus.Ok, null, DateTimeOffset.FromUnixTimeMilliseconds(1795801500000)),
            ],
            checks);
    }

    [Fact]
    public async Task Cards_from_before_keep_their_owner_and_products_and_none_of_them_is_an_estimate()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddTracker(new TrackerOptions { DataDirectory = _folder.Path })
            .BuildServiceProvider();

        // A database as the version before left it: one person, one card with a product.
        var alex = Guid.NewGuid();
        var card = Guid.NewGuid();
        await using (var db = await services.GetRequiredService<IDbContextFactory<TrackerDbContext>>().CreateDbContextAsync(Ct))
        {
            await db.GetService<IMigrator>().MigrateAsync("ReviewDismissalBatches", Ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO \"People\" (\"Id\", \"Name\") VALUES ({alex}, 'Alex')", Ct);
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "Cards" ("Id", "PersonId", "LastFour", "OpenedOn", "ClosedOn", "AnniversaryMonth", "AnniversaryDay", "AnnualFeeCents")
                VALUES ({card}, {alex}, '1005', '2025-05-06', NULL, 5, 6, NULL)
                """,
                Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO \"CardProducts\" (\"CardId\", \"ProductId\", \"From\") VALUES ({card}, 'amex-gold', '2025-05-06')", Ct);
        }

        await services.MigrateTrackerDatabaseAsync(Ct);

        var restored = await services.GetRequiredService<ITrackerStore>().FindCardAsync(card, Ct);
        Assert.NotNull(restored);
        Assert.Equal((alex, "1005", false), (restored.PersonId, restored.LastFour, restored.OpenedOnEstimated));
        Assert.Equal("amex-gold", restored.CurrentProductId);
    }
}
