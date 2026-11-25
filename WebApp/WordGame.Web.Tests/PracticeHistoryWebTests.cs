using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Turso;
using WordGame.Web.Data;
using WordGame.Web.Models;
using WordGame.Web.Tests.Support;

namespace WordGame.Web.Tests;

public sealed class PracticeHistoryWebTests
{
    const string HistoryUrl = "/api/practice/history?start=2026-11-25T00:00:00Z&end=2026-11-26T00:00:00Z";
    static readonly DateTimeOffset AnsweredAt = DateTimeOffset.Parse("2026-11-25T12:00:00Z", CultureInfo.InvariantCulture);
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task MissingHistoryReturnsAnEmptyPageWithoutCreatingTables()
    {
        using var database = new TemporaryWordGameDatabase();
        byte[] before = database.ComputeHash();
        await using var factory = WordGameWebApplicationFactory.Create(database.DatabasePath);
        using HttpClient client = factory.CreateClient();

        PracticeHistoryResponse page = await ReadPageAsync(client);

        Assert.Empty(page.Entries);
        Assert.Null(page.NextCursor);
        Assert.Equal(new PracticeHistorySummary(0, 0), page.Today);
        Assert.Equal(before, database.ComputeHash());
    }

    [Fact]
    public async Task PagesPreservePreciseTimestampsAndLargeIdsWhenNewAnswersArrive()
    {
        using var database = new TemporaryWordGameDatabase();
        const long firstId = 9_007_199_254_740_993;
        for (int index = 0; index < 65; index++)
            Insert(database.DatabasePath, firstId + index, AnsweredAt.AddTicks(index / 2), index % 4 != 0,
                direction: index % 2 == 0 ? "JpToCn" : "CnToJp");
        await using var factory = WordGameWebApplicationFactory.Create(database.DatabasePath);
        using HttpClient client = factory.CreateClient();
        byte[] before = database.ComputeHash();

        PracticeHistoryResponse first = await ReadPageAsync(client);
        Assert.Equal(30, first.Entries.Count);
        Assert.Equal(new PracticeHistorySummary(65, 48), first.Today);
        Assert.Equal(17, first.Today!.WrongAnswers);
        Assert.Equal(AnsweredAt.AddTicks(17).UtcDateTime.ToString("O", CultureInfo.InvariantCulture), first.NextCursor!.AnsweredAt);
        Assert.Equal(before, database.ComputeHash());
        Insert(database.DatabasePath, long.MaxValue, AnsweredAt.AddHours(1), true);
        byte[] afterInsert = database.ComputeHash();

        PracticeHistoryResponse second = await ReadPageAsync(client, first.NextCursor);
        PracticeHistoryResponse third = await ReadPageAsync(client, second.NextCursor);
        PracticeHistoryEntry[] entries = first.Entries.Concat(second.Entries).Concat(third.Entries).ToArray();

        Assert.Equal(30, second.Entries.Count);
        Assert.Equal(5, third.Entries.Count);
        Assert.Null(second.Today);
        Assert.Null(third.NextCursor);
        Assert.Equal(Enumerable.Range(0, 65).Reverse().Select(index => (firstId + index).ToString(CultureInfo.InvariantCulture)),
            entries.Select(entry => entry.Id));
        Assert.Equal(65, entries.Select(entry => entry.Id).Distinct().Count());
        Assert.All(entries, entry =>
        {
            Assert.Equal("整う", entry.Word);
            Assert.Equal("ととのう", entry.Reading);
            Assert.Equal("整理", entry.Translation);
            Assert.NotNull(entry.Direction);
        });
        Assert.Equal(afterInsert, database.ComputeHash());
    }

    [Fact]
    public async Task DeletedWordsAndUnknownDirectionsKeepTheirHistoryRows()
    {
        using var database = new TemporaryWordGameDatabase();
        Insert(database.DatabasePath, 1, AnsweredAt, false, number: 9999, direction: "OlderMode");
        await using var factory = WordGameWebApplicationFactory.Create(database.DatabasePath);
        using HttpClient client = factory.CreateClient();

        PracticeHistoryResponse page = await ReadPageAsync(client);

        PracticeHistoryEntry entry = Assert.Single(page.Entries);
        Assert.Equal(9999, entry.Number);
        Assert.Null(entry.Word);
        Assert.Null(entry.Direction);
        Assert.False(entry.IsCorrect);
        Assert.Equal(new PracticeHistorySummary(1, 0), page.Today);
    }

    [Fact]
    public async Task HistoryReflectsAnswersAndTheirCorrectionsThroughThePracticeEndpoints()
    {
        using var database = new TemporaryWordGameDatabase();
        await using var factory = WordGameWebApplicationFactory.Create(database.DatabasePath, new FixedTimeProvider(AnsweredAt));
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage started = await client.PostAsJsonAsync("/api/practice/sessions", new
        {
            minNumber = 1, maxNumber = 1, mode = "FullRandom", direction = "JpToCn"
        });
        started.EnsureSuccessStatusCode();
        StartPracticeResponse session = (await started.Content.ReadFromJsonAsync<StartPracticeResponse>(JsonOptions))!;
        string sessionUrl = $"/api/practice/sessions/{session.SessionId}";
        using HttpResponseMessage answered = await client.PostAsJsonAsync(sessionUrl + "/answer", new { answer = "ととのう" });
        answered.EnsureSuccessStatusCode();
        PracticeAnswerResponse answer = (await answered.Content.ReadFromJsonAsync<PracticeAnswerResponse>(JsonOptions))!;
        PracticeHistoryResponse first = await ReadPageAsync(client);
        Assert.True(Assert.Single(first.Entries).IsCorrect);
        Assert.Equal(new PracticeHistorySummary(1, 1), first.Today);

        using HttpResponseMessage corrected = await client.PostAsJsonAsync(sessionUrl + "/mark-wrong", new { answerId = answer.AnswerId });
        corrected.EnsureSuccessStatusCode();
        PracticeHistoryResponse updated = await ReadPageAsync(client);

        PracticeHistoryEntry entry = Assert.Single(updated.Entries);
        Assert.False(entry.IsCorrect);
        Assert.Equal(first.Entries[0].Id, entry.Id);
        Assert.Equal(AnsweredAt, entry.AnsweredAt);
        Assert.Equal(new PracticeHistorySummary(1, 0), updated.Today);
    }

    [Fact]
    public async Task TursoSelectionReadsItsOwnHistoryUsingTheTursoProvider()
    {
        using var local = new TemporaryWordGameDatabase();
        using var cloud = new TemporaryWordGameDatabase();
        Insert(local.DatabasePath, 11, AnsweredAt, false);
        Insert(cloud.DatabasePath, 22, AnsweredAt, true, number: 2);
        await using var factory = WordGameWebApplicationFactory.Create(local.DatabasePath).WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:TursoUrl"] = "https://wordgame.invalid",
                ["Database:TursoAuthToken"] = "unused-test-token"
            }));
            builder.ConfigureServices(services => services.AddScoped<IReadOnlyWordGameConnectionFactory>(provider =>
                provider.GetRequiredService<WordGameDatabaseSelection>().Source == WordGameDatabaseSource.Turso
                    ? new FixtureTursoFactory(cloud.DatabasePath)
                    : provider.GetRequiredService<SqliteReadOnlyWordGameConnectionFactory>()));
        });
        using HttpClient client = factory.CreateClient();

        PracticeHistoryResponse cloudPage = await ReadPageAsync(client, source: "Turso");
        PracticeHistoryResponse localPage = await ReadPageAsync(client);

        Assert.Equal("22", Assert.Single(cloudPage.Entries).Id);
        Assert.Equal("習得", cloudPage.Entries[0].Word);
        Assert.Equal(new PracticeHistorySummary(1, 1), cloudPage.Today);
        Assert.Equal("11", Assert.Single(localPage.Entries).Id);
        Assert.Equal(new PracticeHistorySummary(1, 0), localPage.Today);
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData("2026-11-25T12:00:00Z", null)]
    [InlineData("invalid", "1")]
    [InlineData("", "1")]
    [InlineData("2026-11-25T12:00:00Z", "invalid")]
    [InlineData("2026-11-25T12:00:00Z", "9223372036854775808")]
    public async Task InvalidCursorsAreRejected(string? before, string? id)
    {
        using var database = new TemporaryWordGameDatabase();
        await using var factory = WordGameWebApplicationFactory.Create(database.DatabasePath);
        using HttpClient client = factory.CreateClient();
        string url = HistoryUrl;
        if (before is not null) url += "&before=" + Uri.EscapeDataString(before);
        if (id is not null) url += "&beforeId=" + Uri.EscapeDataString(id);

        using HttpResponseMessage response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("2026-11-26T00:00:00Z")]
    [InlineData("2026-11-24T00:00:00Z")]
    public async Task InvalidDayRangesAreRejected(string start)
    {
        using var database = new TemporaryWordGameDatabase();
        await using var factory = WordGameWebApplicationFactory.Create(database.DatabasePath);
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync($"/api/practice/history?start={start}&end=2026-11-26T00:00:00Z");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    static async Task<PracticeHistoryResponse> ReadPageAsync(HttpClient client, PracticeHistoryCursor? cursor = null, string source = "Local")
    {
        string url = HistoryUrl;
        if (cursor is not null)
            url += "&before=" + Uri.EscapeDataString(cursor.AnsweredAt) + "&beforeId=" + Uri.EscapeDataString(cursor.Id);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-WordGame-Database", source);
        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<PracticeHistoryResponse>(JsonOptions))!;
    }

    static void Insert(string path, long id, DateTimeOffset timestamp, bool correct, int number = 1, string direction = "JpToCn")
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadWrite
        }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS PracticeHistory (
                Id INTEGER PRIMARY KEY, Number INTEGER NOT NULL, Mode TEXT NOT NULL,
                AnsweredAt TEXT NOT NULL, IsCorrect INTEGER NOT NULL
            );
            INSERT INTO PracticeHistory VALUES ($id, $number, $mode, $timestamp, $correct)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$number", number);
        command.Parameters.AddWithValue("$mode", direction);
        command.Parameters.AddWithValue("$timestamp", timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$correct", correct ? 1 : 0);
        command.ExecuteNonQuery();
    }

    sealed class FixtureTursoFactory(string path) : IReadOnlyWordGameConnectionFactory
    {
        public async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
        {
            var settings = new DbConnectionStringBuilder { ["Data Source"] = path };
            var connection = new TursoConnection(settings.ConnectionString);
            try
            {
                await connection.OpenAsync(cancellationToken);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }
    }
}
