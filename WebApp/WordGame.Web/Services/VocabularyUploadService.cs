using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using WordGame.Editor.VocabularyImport;
using WordGame.Web.Data;

namespace WordGame.Web.Services;

internal sealed class VocabularyUploadService(
    IWordGameDatabasePathResolver pathResolver,
    IOptions<WordGameDatabaseOptions> options,
    [FromKeyedServices(WordGameDatabaseSource.Turso)] IReadWriteWordGameConnectionFactory cloudFactory,
    IMemoryCache cache)
{
    const string RootLabel = "本機 WordGame.db";
    const string TemplateLabel = "StreamingAssets 範本";
    const string TursoLabel = "雲端 Turso";
    const int WriteBatchSize = 100;
    static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(15);

    readonly SemaphoreSlim importGate = new(1);

    public async Task<VocabularyUploadPreview> PreviewAsync(string csv, CancellationToken cancellationToken)
    {
        EnsureCloudConfigured();
        IReadOnlyList<VocabularyRecord> incoming = VocabularyCsvReader.ReadText(csv);
        await importGate.WaitAsync(cancellationToken);
        try
        {
            await using DbConnection cloud = await cloudFactory.OpenAsync(cancellationToken);
            using SqliteConnection local = OpenLocalDatabases(writable: false);
            UploadPlan plan = await ReadPlanAsync(incoming, local, null, cloud, null, cancellationToken);
            Guid previewId = Guid.NewGuid();
            cache.Set(previewId, new SavedPreview(incoming, plan.Fingerprint), PreviewLifetime);
            return new VocabularyUploadPreview(
                previewId,
                incoming.Count,
                plan.HasChanges,
                Summarize(plan));
        }
        finally
        {
            importGate.Release();
        }
    }

    public async Task<VocabularyUploadResult> ApplyAsync(Guid previewId, CancellationToken cancellationToken)
    {
        EnsureCloudConfigured();
        await importGate.WaitAsync(cancellationToken);
        bool localSynced = false;
        try
        {
            if (!cache.TryGetValue(previewId, out SavedPreview? preview) || preview is null)
                throw new VocabularyUploadConflict("預覽已失效，請重新預覽。");

            await using DbConnection cloud = await cloudFactory.OpenAsync(cancellationToken);
            await using DbTransaction cloudTransaction = await cloud.BeginTransactionAsync(cancellationToken);
            using SqliteConnection local = OpenLocalDatabases(writable: true);
            using SqliteTransaction localTransaction = local.BeginTransaction(deferred: false);
            UploadPlan plan = await ReadPlanAsync(
                preview.Records, local, localTransaction, cloud, cloudTransaction, cancellationToken);

            if (!string.Equals(preview.Fingerprint, plan.Fingerprint, StringComparison.Ordinal))
            {
                cache.Remove(previewId);
                throw new VocabularyUploadConflict("資料庫在預覽後有變更，請重新預覽再匯入。");
            }

            string? backupDirectory = BackupLocalChanges(plan);
            await WriteAsync(local, localTransaction, "main.Vocabulary", plan.Root.RecordsToWrite, cancellationToken);
            await WriteAsync(local, localTransaction, "template.Vocabulary", plan.Template.RecordsToWrite, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            localTransaction.Commit();
            localSynced = true;
            cache.Remove(previewId);

            if (plan.Cloud.ChangeCount > 0)
            {
                // Finish the remote write even if the browser disconnects after the local commit.
                await WriteAsync(cloud, cloudTransaction, "Vocabulary", plan.Cloud.RecordsToWrite, CancellationToken.None);
                await cloudTransaction.CommitAsync(CancellationToken.None);
            }

            return new VocabularyUploadResult(backupDirectory, Summarize(plan));
        }
        catch (Exception exception) when (localSynced)
        {
            throw new VocabularyCloudSyncFailure(exception);
        }
        finally
        {
            importGate.Release();
        }
    }

    void EnsureCloudConfigured()
    {
        if (!options.Value.IsTursoConfigured())
            throw new VocabularyUploadConflict("請先設定 Turso 資料庫網址和讀寫權杖，再匯入單字。");
    }

    SqliteConnection OpenLocalDatabases(bool writable)
    {
        string localPath = pathResolver.GetDatabasePath();
        string templatePath = GetTemplatePath(localPath);
        if (!File.Exists(localPath) || !File.Exists(templatePath))
            throw new VocabularyUploadConflict("找不到 WordGame.db 或 Assets/StreamingAssets/WordGame.db。");

        SqliteConnection connection = OpenSqlite(
            localPath, writable ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly);
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "ATTACH DATABASE $path AS template";
            string templateUri = new Uri(templatePath).AbsoluteUri + (writable ? "?mode=rw" : "?mode=ro");
            command.Parameters.AddWithValue("$path", templateUri);
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    async Task<UploadPlan> ReadPlanAsync(
        IReadOnlyList<VocabularyRecord> incoming,
        DbConnection local,
        DbTransaction? localTransaction,
        DbConnection cloud,
        DbTransaction? cloudTransaction,
        CancellationToken cancellationToken)
    {
        Dictionary<int, VocabularyRecord> rootRows = await ReadAsync(local, localTransaction, "main.Vocabulary", cancellationToken);
        Dictionary<int, VocabularyRecord> templateRows = await ReadAsync(local, localTransaction, "template.Vocabulary", cancellationToken);
        Dictionary<int, VocabularyRecord> cloudRows = await ReadAsync(cloud, cloudTransaction, "Vocabulary", cancellationToken);
        Dictionary<int, VocabularyRecord> target = VocabularyImportService.BuildTargetRecords(rootRows, incoming);
        string localPath = pathResolver.GetDatabasePath();
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new[] { rootRows.Values.ToArray(), templateRows.Values.ToArray(), cloudRows.Values.ToArray() })));
        return new UploadPlan(
            fingerprint,
            VocabularyImportService.BuildDatabasePlan(RootLabel, localPath, rootRows, target),
            VocabularyImportService.BuildDatabasePlan(TemplateLabel, GetTemplatePath(localPath), templateRows, target),
            VocabularyImportService.BuildDatabasePlan(TursoLabel, string.Empty, cloudRows, target));
    }

    static async Task<Dictionary<int, VocabularyRecord>> ReadAsync(
        DbConnection connection, DbTransaction? transaction, string table, CancellationToken cancellationToken)
    {
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = VocabularyImportService.SelectVocabularySql.Replace("FROM Vocabulary", $"FROM {table}");
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        var records = new Dictionary<int, VocabularyRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            VocabularyRecord record = VocabularyImportService.ReadVocabularyRecord(reader);
            if (!records.TryAdd(record.Number, record))
                throw new InvalidDataException($"資料庫含有重複番号 {record.Number}。");
        }
        return records;
    }

    static async Task WriteAsync(
        DbConnection connection,
        DbTransaction transaction,
        string table,
        IReadOnlyList<VocabularyRecord> records,
        CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return;

        foreach (VocabularyRecord[] batch in records.Chunk(WriteBatchSize))
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            var values = new List<string>(batch.Length);
            for (int index = 0; index < batch.Length; index++)
            {
                VocabularyRecord record = batch[index];
                string prefix = $"@row{index}_";
                command.AddParameter(prefix + "number", record.Number);
                command.AddParameter(prefix + "word", record.Word);
                command.AddParameter(prefix + "kana", record.Kana);
                command.AddParameter(prefix + "chinese", record.Chinese);
                command.AddParameter(prefix + "example", record.Example);
                command.AddParameter(prefix + "type", record.Type);
                command.AddParameter(prefix + "note", record.Note);
                values.Add($"({prefix}number, {prefix}word, {prefix}kana, {prefix}chinese, {prefix}example, {prefix}type, {prefix}note)");
            }

            command.CommandText = VocabularyImportService.UpsertVocabularySql
                .Replace("INSERT INTO Vocabulary", $"INSERT INTO {table}")
                .Replace("(@number, @word, @kana, @chinese, @example, @type, @note)", string.Join(", ", values));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        Dictionary<int, VocabularyRecord> written = await ReadAsync(connection, transaction, table, cancellationToken);
        foreach (VocabularyRecord record in records)
        {
            if (!written.TryGetValue(record.Number, out VocabularyRecord? actual) || !record.HasSameContent(actual))
                throw new InvalidDataException($"番号 {record.Number} 寫入後驗證失敗。");
        }
    }

    static string? BackupLocalChanges(UploadPlan plan)
    {
        if (plan.Root.ChangeCount + plan.Template.ChangeCount == 0)
            return null;

        string root = Path.GetDirectoryName(plan.Root.DatabasePath)!;
        string directoryName = $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}";
        string directory = Path.Combine(root, "DatabaseBackups", "VocabularyImport", directoryName);
        Directory.CreateDirectory(directory);

        BackupDatabase(plan.Root, Path.Combine(directory, "TestMode.WordGame.db"));
        BackupDatabase(plan.Template, Path.Combine(directory, "StreamingAssets.WordGame.db"));
        return directory;
    }

    static void BackupDatabase(DatabaseImportPlan plan, string destinationPath)
    {
        if (plan.ChangeCount == 0)
            return;

        using SqliteConnection source = OpenSqlite(plan.DatabasePath, SqliteOpenMode.ReadOnly);
        using SqliteConnection destination = OpenSqlite(destinationPath, SqliteOpenMode.ReadWriteCreate);
        source.BackupDatabase(destination);
    }

    static SqliteConnection OpenSqlite(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(path).AbsoluteUri,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    static string GetTemplatePath(string localPath) =>
        Path.Combine(Path.GetDirectoryName(localPath)!, "Assets", "StreamingAssets", "WordGame.db");

    static VocabularyUploadDatabase[] Summarize(UploadPlan plan) =>
        new[] { plan.Root, plan.Template, plan.Cloud }.Select(item => new VocabularyUploadDatabase(
            item.DisplayName, item.AddedCount, item.UpdatedCount, item.UnchangedCount, item.ExtraCount)).ToArray();

    sealed record SavedPreview(IReadOnlyList<VocabularyRecord> Records, string Fingerprint);

    sealed record UploadPlan(string Fingerprint, DatabaseImportPlan Root, DatabaseImportPlan Template, DatabaseImportPlan Cloud)
    {
        public bool HasChanges => Root.ChangeCount > 0 || Template.ChangeCount > 0 || Cloud.ChangeCount > 0;
    }
}

internal sealed record VocabularyUploadDatabase(
    string Name, int AddedCount, int UpdatedCount, int UnchangedCount, int ExtraCount);

internal sealed record VocabularyUploadPreview(
    Guid PreviewId, int CsvRecordCount, bool HasChanges, VocabularyUploadDatabase[] Databases);

internal sealed record VocabularyUploadResult(string? BackupDirectory, VocabularyUploadDatabase[] Databases);

internal sealed class VocabularyUploadConflict(string message) : Exception(message);

internal sealed class VocabularyCloudSyncFailure(Exception innerException) : Exception(
    "兩份本機資料庫已同步。Turso 寫入結果未確認，請用同一份 CSV 重新預覽並匯入，以完成同步。", innerException);
