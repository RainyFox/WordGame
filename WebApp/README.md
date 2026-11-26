# WordGame Web

This directory will contain the browser-based vocabulary practice application.
It is kept outside `Assets` so Unity does not import or compile the web project.

## Database boundary

- Read vocabulary and store practice progress in the same database. The default
  is `../WordGame.db`. Turso can be selected in the Web backend configuration.
- Keep `Vocabulary` read-only during practice. The CSV upload updates it after
  an explicit preview and confirmation.
- Update `UserProgress` and append completed answers to `PracticeHistory` while
  practicing. The history table and its timestamp index are created automatically
  with the first completed answer.
- When using local SQLite, do not run the Unity practice scene and the web
  practice server at the same time.

## Planned structure

- `WordGame.Web/Data`: SQLite access and database queries.
- `WordGame.Web/Models`: request, response, vocabulary, and progress models.
- `WordGame.Web/Services`: session, question selection, and review scheduling logic.
- `WordGame.Web/wwwroot`: browser HTML, CSS, and JavaScript.
- `WordGame.Web.Tests`: unit and database integration tests.

## Current status

Phase 5 provides an ASP.NET Core practice application that:

- binds to `http://127.0.0.1:5276`;
- uses the project-root `WordGame.db` or the configured Turso database;
- reports database health through `/api/health`;
- reports vocabulary count and types through `/api/vocabulary/summary`;
- filters practice words by actual `番号` range and `タイプ`;
- supports Japanese-to-kana and Chinese-to-Japanese questions;
- shuffles every matching word without repeats inside a round;
- selects proficiency-review questions with the same new/due ratio, overdue
  weight, and closest-review fallback as the Unity application;
- supports retrying a wrong answer or revealing an unknown answer;
- provides four shuffled choices with same-type distractors and a cross-type
  fallback only when a type has fewer than three distinct distractors;
- supports showing or hiding choices, number keys, arrow-key navigation,
  automatic focus, and IME-safe Enter handling;
- records `UserProgress` once per completed question;
- treats a correct answer after any wrong attempt as one wrong result;
- allows marking the current correct answer as wrong after viewing its meaning;
- updates proficiency, answer totals, `LastAnswer`, and `NextReview`;
- displays today's completed-question count in both setup and practice views;
- prevents duplicate browser and server-side settlement requests;
- explains when another application has locked the SQLite database;
- serves the complete browser practice flow from `WordGame.Web/wwwroot`.

Practice sessions are kept in server memory and expire after eight hours of
inactivity. Leaving after a wrong attempt records one wrong result; leaving an
untouched question does not change progress.

### Daily practice count

The header counts each settled question once across both modes and directions.
Repeating a word counts again; retries within one question do not. Revealing an
answer or leaving after a wrong attempt also counts as one completed question,
matching the existing progress rules. Untouched questions do not count.

Each settlement appends a UTC timestamp to `PracticeHistory` in the same
transaction as its progress update. `/api/practice/daily-summary?start=...&end=...`
counts timestamps from the inclusive start to the exclusive end. The browser
sends its local midnight boundaries, including daylight-saving changes, and
refreshes after settlements, on returning to the page, and every minute while
visible. Counts survive page refreshes and server restarts.

Daily counts start with this feature's first recorded answer. Existing
`LastAnswer` values cannot recover repeated answers from before the update.
Answers made in the Unity application are not added to the web history.

### Vocabulary notes

After an answer is revealed, notes from the vocabulary's `備考` field appear
below its example sentence. Text and line breaks are preserved. HTTP, HTTPS,
and `www.` links open in a new tab. Empty notes hide the notes row.

### Recent practice history

Choose **練習紀錄** next to today's practice count to view the selected local or
Turso database's answers, newest first and grouped by the browser's local date.
The page shows today's correct and wrong totals. Expand a word for its meaning,
or load 30 older records at a time. Returning to settings keeps the current form.
History reads use the existing table and return an empty list when it is absent.
Turso history includes answers recorded by both the Web and Android apps.

### Correcting a result

After a correct answer is revealed, the "這題算錯" button can change that
question's result to wrong before advancing. It removes the correct credit and
adds one wrong credit, calculates proficiency from the value before the answer
(including the zero and maximum boundaries), and schedules review one day after
the original answer time. It updates the existing history row and preserves the
answer timestamp and daily count. Already-wrong questions cannot be corrected
again. Corrections and progress updates share a transaction; duplicate or stale
requests are rejected. If another session has since practiced the same word in
the same direction, correction is rejected to preserve the newer progress.

### Proficiency review selection

- New and due questions are kept in separate pools.
- When both pools contain candidates, the new-pool probability is set by
  `ProficiencyQuestionSelector.NewCandidateSelectionRate`; the remaining
  probability selects from the due pool.
- `/api/practice/options` returns that same value as `newCandidateSelectionRate`,
  and the settings screen formats it as a percentage. Changing the constant and
  rebuilding/restarting the web server updates both selection and the UI.
- Unity has a separate `NewCandidateSelectionRate` constant in
  `Assets/Scripts/GameManager.cs`.
- If either pool is empty, the other pool is used automatically.
- Future questions have zero selection weight.
- Due-question weight is `1 + log2(elapsed interval / scheduled interval)`.
- If neither pool contains a candidate, the question with the closest
  `NextReview` is selected.
- Time and randomness are injectable so boundary and distribution tests remain
  deterministic.

## Development

Requirements: .NET 10 SDK.

For normal daily use, double-click `../StartWordGameWeb.cmd`. It waits for the
application to become ready and then opens `http://127.0.0.1:5276/` in the
default browser. Keep the command window open while practicing and press
`Ctrl+C` to stop the server.

Run the application manually:

```powershell
dotnet run --project WebApp/WordGame.Web/WordGame.Web.csproj
```

### Turso

Choose Local SQLite or Turso in the database menu on the practice settings
screen. Returning to settings ends the current practice session before switching.

Set `Database:UseTurso` to `true` to default to Turso, `Database:TursoUrl` to the database URL, and
`Database:TursoAuthToken` to a token with write access to that database. For
local development, use the project's .NET User Secrets. For a hosted backend,
set `Database__UseTurso`, `Database__TursoUrl`, and `Database__TursoAuthToken`
as environment variables. `/api/health` reports the selected database location
and vocabulary count.

To default to local SQLite for one run, override the setting at startup:

```powershell
dotnet run --project WebApp/WordGame.Web/WordGame.Web.csproj -- --Database:UseTurso=false
```

Each practice session reads and saves progress in its selected database. If a
Turso connection fails, choose Local SQLite in the settings menu to practice
with the local database.

### Import vocabulary

On the practice settings screen, choose **上傳單字 CSV**, select a UTF-8 CSV,
and choose **預覽變更**. Use the same columns as the Unity importer:
`番号,単語,かな,中国語,例,タイプ,備考`. The number must be positive and unique
within the file. Confirm to add new numbers and update existing ones.

The import previews all three databases regardless of the selected practice
source. It uses the project-root `WordGame.db` as the base, applies the CSV
rows to it, and synchronizes that vocabulary to
`Assets/StreamingAssets/WordGame.db` and the configured Turso database.
Each destination keeps its extra entries and practice progress.

Changed local databases are backed up under `DatabaseBackups/VocabularyImport`
before writing. The two local files update before Turso. If Turso fails after
the local update, preview and confirm the same CSV again to finish syncing.

## Tests

Run all tests:

```powershell
dotnet test WebApp/WordGame.Web.sln
```

The integration suite creates disposable SQLite databases and also copies the
project-root `WordGame.db` into a temporary directory for a complete practice
flow. Tests never write to the source database.
