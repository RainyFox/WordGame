using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Turso;
using WordGame.Web.Data;
using WordGame.Web.Models;
using WordGame.Web.Tests.Support;

namespace WordGame.Web.Tests;

public sealed class VocabularyUploadTests
{
    const string Endpoint = "/api/vocabulary/import";
    const string Header = "番号,単語,かな,中国語,例,タイプ,備考";
    const string Csv = Header + "\r\n" +
        "1,整う,ととのう,整齊,\"部屋が整う,\r\n予定が整う\",通常,補充\r\n" +
        "15,空,そら,天空,,通常,\r\n";

    [Fact]
    public async Task Apply_MergesAllThreeDatabasesAndBacksUpLocals()
    {
        using var fixture = new UploadFixture(useTursoProvider: true);
        Execute(fixture.TemplatePath, "DELETE FROM Vocabulary WHERE 番号 = 2");
        Execute(fixture.CloudPath, "UPDATE Vocabulary SET 中国語 = '舊譯' WHERE 番号 = 2");
        Execute(fixture.CloudPath, "INSERT INTO Vocabulary VALUES (20, '川', 'かわ', '河', '', '通常', '')");
        var originalProgress = fixture.Root.ReadProgress(1, PracticeDirection.JpToCn);
        byte[] originalRoot = fixture.Root.ComputeHash();
        byte[] originalTemplate = File.ReadAllBytes(fixture.TemplatePath);

        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage previewResponse = await PreviewAsync(client, "\uFEFF" + Csv);
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        JsonElement preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, preview.GetProperty("csvRecordCount").GetInt32());
        Assert.True(preview.GetProperty("hasChanges").GetBoolean());
        AssertCounts(preview, (1, 1), (2, 1), (1, 2));
        Assert.Equal(originalRoot, fixture.Root.ComputeHash());
        Assert.Equal(originalTemplate, File.ReadAllBytes(fixture.TemplatePath));
        Assert.Equal("整理", Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 1"));
        Assert.Equal("舊譯", Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 2"));
        Assert.Null(Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));

        using HttpResponseMessage applied = await ApplyAsync(client, preview);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync());
        JsonElement result = await applied.Content.ReadFromJsonAsync<JsonElement>();
        AssertCounts(result, (1, 1), (2, 1), (1, 2));
        string backup = Assert.IsType<string>(result.GetProperty("backupDirectory").GetString());
        Assert.Equal("整理", Scalar(Path.Combine(backup, "TestMode.WordGame.db"),
            "SELECT 中国語 FROM Vocabulary WHERE 番号 = 1"));
        Assert.Equal(3L, Scalar(Path.Combine(backup, "StreamingAssets.WordGame.db"), "SELECT COUNT(*) FROM Vocabulary"));

        foreach (string database in new[] { fixture.Root.DatabasePath, fixture.TemplatePath, fixture.CloudPath })
        {
            Assert.Equal("天空", Scalar(database, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
            Assert.Equal("學習並掌握", Scalar(database, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 2"));
            Assert.Equal("部屋が整う,\n予定が整う", Scalar(database, "SELECT 例 FROM Vocabulary WHERE 番号 = 1"));
            Assert.Equal("補充", Scalar(database, "SELECT 備考 FROM Vocabulary WHERE 番号 = 1"));
            Assert.Equal(4L, Scalar(database, "SELECT TotalCorrect FROM UserProgress WHERE 番号 = 1"));
        }
        Assert.Equal("河", Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 20"));
        Assert.Equal(originalProgress, fixture.Root.ReadProgress(1, PracticeDirection.JpToCn));

        using HttpResponseMessage repeatedResponse = await PreviewAsync(client, Csv);
        repeatedResponse.EnsureSuccessStatusCode();
        JsonElement repeated = await repeatedResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(repeated.GetProperty("hasChanges").GetBoolean());
    }

    [Fact]
    public async Task Apply_RejectsChangedVocabularyAfterPreview()
    {
        using var fixture = new UploadFixture();
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage previewResponse = await PreviewAsync(client, Csv);
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        JsonElement preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Execute(fixture.CloudPath, "UPDATE Vocabulary SET 中国語 = '同時修改' WHERE 番号 = 1");

        using HttpResponseMessage applied = await ApplyAsync(client, preview);
        Assert.Equal(HttpStatusCode.Conflict, applied.StatusCode);
        Assert.Null(Scalar(fixture.Root.DatabasePath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
        Assert.Null(Scalar(fixture.TemplatePath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
        Assert.Equal("同時修改", Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 1"));
    }

    [Fact]
    public async Task Apply_CanRetryOnlyCloudAfterTheLocalCommit()
    {
        using var fixture = new UploadFixture();
        Execute(fixture.CloudPath, """
            CREATE TRIGGER fail_upload BEFORE INSERT ON Vocabulary
            WHEN NEW.番号 = 15 BEGIN SELECT RAISE(ABORT, 'Simulated Turso write failure'); END
            """);
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage previewResponse = await PreviewAsync(client, Csv);
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        JsonElement preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();

        using HttpResponseMessage applied = await ApplyAsync(client, preview);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, applied.StatusCode);
        JsonElement failure = await applied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("兩份本機資料庫已同步", failure.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal("天空", Scalar(fixture.Root.DatabasePath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
        Assert.Equal("天空", Scalar(fixture.TemplatePath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
        Assert.Equal("整理", Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 1"));
        Assert.Null(Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));

        Execute(fixture.CloudPath, "DROP TRIGGER fail_upload");
        using HttpResponseMessage retryResponse = await PreviewAsync(client, Csv);
        retryResponse.EnsureSuccessStatusCode();
        JsonElement retry = await retryResponse.Content.ReadFromJsonAsync<JsonElement>();
        AssertCounts(retry, (0, 0), (0, 0), (1, 1));

        using HttpResponseMessage retried = await ApplyAsync(client, retry);
        retried.EnsureSuccessStatusCode();
        JsonElement result = await retried.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, result.GetProperty("backupDirectory").ValueKind);
        Assert.Equal("天空", Scalar(fixture.CloudPath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
    }

    [Fact]
    public async Task Apply_RollsBackAllWritesWhenTemplateRejectsTheUpload()
    {
        using var fixture = new UploadFixture();
        Execute(fixture.TemplatePath, """
            CREATE TRIGGER fail_upload BEFORE INSERT ON Vocabulary
            WHEN NEW.番号 = 15 BEGIN SELECT RAISE(ABORT, 'Simulated template write failure'); END
            """);
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage previewResponse = await PreviewAsync(client, Csv);
        Assert.True(previewResponse.IsSuccessStatusCode, await previewResponse.Content.ReadAsStringAsync());
        JsonElement preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();

        using HttpResponseMessage applied = await ApplyAsync(client, preview);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, applied.StatusCode);
        foreach (string database in new[] { fixture.Root.DatabasePath, fixture.TemplatePath, fixture.CloudPath })
        {
            Assert.Null(Scalar(database, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
            Assert.Equal("整理", Scalar(database, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 1"));
        }
    }

    [Fact]
    public async Task Preview_RejectsDuplicateNumbersInTheUploadedFile()
    {
        using var fixture = new UploadFixture();
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage response = await PreviewAsync(client, Csv + "15,川,かわ,河,,通常,\r\n");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(Scalar(fixture.Root.DatabasePath, "SELECT 中国語 FROM Vocabulary WHERE 番号 = 15"));
    }

    static Task<HttpResponseMessage> PreviewAsync(HttpClient client, string csv) =>
        client.PostAsync(Endpoint + "/preview", new ByteArrayContent(Encoding.UTF8.GetBytes(csv))
        {
            Headers = { ContentType = new("application/octet-stream") }
        });

    static Task<HttpResponseMessage> ApplyAsync(HttpClient client, JsonElement preview) =>
        client.PostAsJsonAsync(Endpoint + "/apply", new { previewId = preview.GetProperty("previewId").GetGuid() });

    static void AssertCounts(JsonElement result, params (int Added, int Updated)[] counts)
    {
        JsonElement databases = result.GetProperty("databases");
        Assert.Equal(counts.Length, databases.GetArrayLength());
        for (int index = 0; index < counts.Length; index++)
        {
            Assert.Equal(counts[index].Added, databases[index].GetProperty("addedCount").GetInt32());
            Assert.Equal(counts[index].Updated, databases[index].GetProperty("updatedCount").GetInt32());
        }
    }

    static object? Scalar(string path, string sql)
    {
        using SqliteConnection connection = Open(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    static void Execute(string path, string sql)
    {
        using SqliteConnection connection = Open(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            Mode = SqliteOpenMode.ReadWrite
        }.ToString());
        connection.Open();
        return connection;
    }

    sealed class UploadFixture : IDisposable
    {
        public TemporaryWordGameDatabase Root { get; } = new();
        public string TemplatePath { get; }
        public string CloudPath { get; }
        public WebApplicationFactory<Program> Factory { get; }

        public UploadFixture(bool useTursoProvider = false)
        {
            string directory = Path.GetDirectoryName(Root.DatabasePath)!;
            TemplatePath = Path.Combine(directory, "Assets", "StreamingAssets", "WordGame.db");
            Directory.CreateDirectory(Path.GetDirectoryName(TemplatePath)!);
            File.Copy(Root.DatabasePath, TemplatePath);
            CloudPath = Path.Combine(directory, "cloud.db");
            File.Copy(Root.DatabasePath, CloudPath);

            Factory = WordGameWebApplicationFactory.Create(Root.DatabasePath).WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:TursoUrl"] = "https://wordgame.invalid",
                        ["Database:TursoAuthToken"] = "unused-test-token"
                    }));
                builder.ConfigureServices(services => services.AddKeyedSingleton<IReadWriteWordGameConnectionFactory>(
                    WordGameDatabaseSource.Turso, new FixtureCloudConnectionFactory(CloudPath, useTursoProvider)));
            });
        }

        public void Dispose()
        {
            Factory.Dispose();
            Root.Dispose();
        }
    }

    sealed class FixtureCloudConnectionFactory(string path, bool useTursoProvider) : IReadWriteWordGameConnectionFactory
    {
        public async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
        {
            if (!useTursoProvider)
                return Open(path);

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
