using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using WordGame.Web.Data;
using WordGame.Web.Models;
using WordGame.Web.Tests.Support;

namespace WordGame.Web.Tests;

public sealed class PracticeNoteWebTests
{
    const string Note = "動詞的補充說明（保留括號） https://www.youtube.com/watch?v=abc&t=42s\n參考 https://youtu.be/xyz，注意發音。";
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData("JpToCn", false, false)]
    [InlineData("JpToCn", true, false)]
    [InlineData("CnToJp", false, false)]
    [InlineData("CnToJp", true, false)]
    [InlineData("JpToCn", false, true)]
    [InlineData("JpToCn", true, true)]
    [InlineData("CnToJp", false, true)]
    [InlineData("CnToJp", true, true)]
    public async Task NotesReachFeedbackInBothDirectionsThroughBothDatabaseReaders(
        string direction, bool revealAnswer, bool useTursoReader)
    {
        using var database = new TemporaryWordGameDatabase();
        UpdateNote(database.DatabasePath, Note);
        await using var factory = WordGameWebApplicationFactory.Create(database.DatabasePath).WithWebHostBuilder(builder =>
        {
            if (useTursoReader)
                builder.ConfigureServices(services => services.AddScoped<IReadOnlyWordGameConnectionFactory>(
                    _ => new TestTursoConnectionFactory(database.DatabasePath)));
        });
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage started = await client.PostAsJsonAsync("/api/practice/sessions", new
        {
            minNumber = 1, maxNumber = 1, mode = "FullRandom", direction
        });
        started.EnsureSuccessStatusCode();
        JsonElement session = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(session.GetProperty("question").TryGetProperty("note", out _));
        string url = $"/api/practice/sessions/{session.GetProperty("sessionId").GetGuid()}";

        using HttpResponseMessage response = revealAnswer
            ? await client.PostAsync(url + "/reveal", null)
            : await client.PostAsJsonAsync(url + "/answer", new { answer = direction == "JpToCn" ? "ととのう" : "整う" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        PracticeAnswerResponse feedback = (await response.Content.ReadFromJsonAsync<PracticeAnswerResponse>(JsonOptions))!;

        Assert.NotNull(feedback.Reveal);
        Assert.Equal(Note, feedback.Reveal.Note);
        Assert.Equal("部屋が整う", feedback.Reveal.Example);
        using var connection = Open(database.DatabasePath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 備考, 例 FROM Vocabulary WHERE 番号 = 1";
        using SqliteDataReader row = command.ExecuteReader();
        Assert.True(row.Read());
        Assert.Equal(Note, row.GetString(0));
        Assert.Equal("(部屋が)整う", row.GetString(1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n ")]
    public async Task ReadingBlankNotesPreservesTheSourceDatabase(string? note)
    {
        using var database = new TemporaryWordGameDatabase();
        UpdateNote(database.DatabasePath, note);
        byte[] before = database.ComputeHash();
        var repository = new SqlitePracticeVocabularyRepository(
            new SqliteReadOnlyWordGameConnectionFactory(new FixedDatabasePathResolver(database.DatabasePath)));

        VocabularyEntry? word = await repository.GetByNumberAsync(1, CancellationToken.None);

        Assert.NotNull(word);
        Assert.Equal(note ?? "", word.Note);
        Assert.Equal(before, database.ComputeHash());
    }

    static void UpdateNote(string path, string? note)
    {
        using var connection = Open(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE Vocabulary SET 備考 = $note WHERE 番号 = 1";
        command.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }
}
