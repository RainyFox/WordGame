const elements = {
  connectionBadge: document.querySelector("#connectionBadge"),
  connectionText: document.querySelector("#connectionText"),
  vocabularyCount: document.querySelector("#vocabularyCount"),
  databaseName: document.querySelector("#databaseName"),
  databaseSource: document.querySelector("#databaseSource"),
  todayPracticeSummary: document.querySelector("#todayPracticeSummary"),
  todayPracticeCount: document.querySelector("#todayPracticeCount"),
  historyButton: document.querySelector("#openPracticeHistory"),
  setupView: document.querySelector("#setupView"),
  setupForm: document.querySelector("#setupForm"),
  minNumber: document.querySelector("#minNumber"),
  maxNumber: document.querySelector("#maxNumber"),
  vocabularyType: document.querySelector("#vocabularyType"),
  proficiencyModeDescription: document.querySelector("#proficiencyModeDescription"),
  setupError: document.querySelector("#setupError"),
  startButton: document.querySelector("#startButton"),
  practiceView: document.querySelector("#practiceView"),
  endSessionButton: document.querySelector("#endSessionButton"),
  roundProgress: document.querySelector("#roundProgress"),
  roundNumber: document.querySelector("#roundNumber"),
  positionProgress: document.querySelector("#positionProgress"),
  questionPosition: document.querySelector("#questionPosition"),
  questionTotal: document.querySelector("#questionTotal"),
  reviewProgress: document.querySelector("#reviewProgress"),
  reviewCandidateCount: document.querySelector("#reviewCandidateCount"),
  directionLabel: document.querySelector("#directionLabel"),
  questionNumber: document.querySelector("#questionNumber"),
  questionPrompt: document.querySelector("#questionPrompt"),
  answerForm: document.querySelector("#answerForm"),
  answerInput: document.querySelector("#answerInput"),
  submitAnswerButton: document.querySelector("#submitAnswerButton"),
  toggleChoicesButton: document.querySelector("#toggleChoicesButton"),
  multipleChoicePanel: document.querySelector("#multipleChoicePanel"),
  multipleChoiceGrid: document.querySelector("#multipleChoiceGrid"),
  answerFeedback: document.querySelector("#answerFeedback"),
  revealPanel: document.querySelector("#revealPanel"),
  revealedAnswer: document.querySelector("#revealedAnswer"),
  translationLabel: document.querySelector("#translationLabel"),
  revealedTranslation: document.querySelector("#revealedTranslation"),
  exampleRow: document.querySelector("#exampleRow"),
  revealedExample: document.querySelector("#revealedExample"),
  noteRow: document.querySelector("#noteRow"),
  revealedNote: document.querySelector("#revealedNote"),
  resultProficiency: document.querySelector("#resultProficiency"),
  resultNextReview: document.querySelector("#resultNextReview"),
  revealButton: document.querySelector("#revealButton"),
  markWrongButton: document.querySelector("#markWrongButton"),
  nextButton: document.querySelector("#nextButton")
};

const state = {
  sessionId: null,
  databaseSource: null,
  databaseOptionsRequest: 0,
  mode: "FullRandom",
  direction: "JpToCn",
  readyForNext: false,
  answerId: null,
  composingAnswer: false,
  requestInFlight: false,
  selectedChoiceButton: null,
  dailySummaryRequest: 0
};

const numberFormatter = new Intl.NumberFormat("zh-TW");
const databaseLabels = { Local: "本機 SQLite", Turso: "雲端 Turso" };
const percentFormatter = new Intl.NumberFormat("zh-TW", {
  style: "percent",
  maximumFractionDigits: 2
});

async function initialize() {
  try {
    const config = await fetchJson("/api/database/options", { cache: "no-store" });
    const tursoOption = elements.databaseSource.querySelector('option[value="Turso"]');
    tursoOption.disabled = !config.tursoConfigured;
    if (tursoOption.disabled)
      tursoOption.textContent += "（未設定）";
    elements.databaseSource.disabled = false;
    await selectDatabase(config.defaultSource);
  } catch (error) {
    showConnectionError(error);
  }
}

async function selectDatabase(source) {
  practiceHistory.close(false);
  const requestId = ++state.databaseOptionsRequest;
  state.databaseSource = source;
  elements.historyButton.disabled = false;
  elements.databaseSource.value = source;
  elements.startButton.disabled = true;
  elements.connectionBadge.className = "connection-badge connection-badge--loading";
  elements.connectionText.textContent = `正在連接${databaseLabels[source]}`;
  elements.databaseName.textContent = databaseLabels[source];
  elements.vocabularyCount.textContent = "—";
  elements.todayPracticeCount.textContent = "—";
  state.dailySummaryRequest++;
  hideSetupError();

  try {
    const [health, options] = await Promise.all([
      fetchJson("/api/health", { cache: "no-store" }),
      fetchJson("/api/practice/options", { cache: "no-store" })
    ]);
    if (requestId !== state.databaseOptionsRequest)
      return;
    showConnectedState(health);
    populatePracticeOptions(options);
    await refreshDailySummary();
  } catch (error) {
    if (requestId === state.databaseOptionsRequest)
      showConnectionError(error);
  }
}

function getTodayRange() {
  const now = new Date();
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const end = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1);
  return { start: start.toISOString(), end: end.toISOString() };
}

async function refreshDailySummary() {
  if (!state.databaseSource)
    return;
  practiceHistory.refreshForNewDay();

  const requestId = ++state.dailySummaryRequest;
  const range = getTodayRange();
  const query = new URLSearchParams(range);
  try {
    const summary = await fetchJson(`/api/practice/daily-summary?${query}`, {
      cache: "no-store"
    });
    if (requestId !== state.dailySummaryRequest || range.start !== getTodayRange().start)
      return;
    elements.todayPracticeCount.textContent = numberFormatter.format(summary.completedQuestions);
    elements.todayPracticeSummary.title = "每完成一題計 1 題；同一單字重複練習也計入";
  } catch (error) {
    if (requestId !== state.dailySummaryRequest)
      return;
    elements.todayPracticeCount.textContent = "—";
    elements.todayPracticeSummary.title = `今日統計暫時無法載入：${error.message}，稍後會自動重試。`;
  }
}

async function fetchJson(url, options = {}) {
  const response = await fetch(url, {
    ...options,
    headers: {
      Accept: "application/json",
      ...(options.body ? { "Content-Type": "application/json" } : {}),
      ...(state.databaseSource ? { "X-WordGame-Database": state.databaseSource } : {}),
      ...options.headers
    }
  });

  if (!response.ok) {
    const payload = await response.json().catch(() => null);
    throw new Error(payload?.message ?? payload?.detail ?? `HTTP ${response.status}`);
  }

  return response.status === 204 ? null : response.json();
}

function showConnectedState(health) {
  elements.connectionBadge.className = "connection-badge connection-badge--ok";
  elements.connectionText.textContent = `${databaseLabels[state.databaseSource]}已連線`;
  elements.vocabularyCount.textContent = numberFormatter.format(health.vocabularyCount);
}

function showConnectionError(error) {
  elements.connectionBadge.className = "connection-badge connection-badge--error";
  elements.connectionText.textContent = "資料庫連線失敗";
  showSetupError(error.message);
}

function populatePracticeOptions(options) {
  elements.minNumber.value = options.minNumber;
  elements.maxNumber.value = options.maxNumber;
  elements.minNumber.min = options.minNumber;
  elements.minNumber.max = options.maxNumber;
  elements.maxNumber.min = options.minNumber;
  elements.maxNumber.max = options.maxNumber;

  const typeOptions = options.types.map(createTypeOption);
  elements.vocabularyType.length = 1;
  elements.vocabularyType.value = "";
  elements.vocabularyType.append(...typeOptions);
  elements.startButton.disabled = options.maxNumber === 0;

  if (Number.isFinite(options.newCandidateSelectionRate)) {
    const newQuestionRate = percentFormatter.format(options.newCandidateSelectionRate);
    elements.proficiencyModeDescription.textContent = `新題 ${newQuestionRate}，其餘依到期日與逾期權重出題`;
  }
}

function createTypeOption(type) {
  const option = document.createElement("option");
  option.value = type;
  option.textContent = type;
  return option;
}

async function startPractice(event) {
  event.preventDefault();
  if (elements.startButton.disabled)
    return;
  hideSetupError();

  const request = readPracticeSettings();
  if (!request)
    return;

  setButtonBusy(elements.startButton, true, "正在準備題目……");
  elements.databaseSource.disabled = true;
  try {
    const response = await fetchJson("/api/practice/sessions", {
      method: "POST",
      body: JSON.stringify(request)
    });
    state.sessionId = response.sessionId;
    state.mode = request.mode;
    state.direction = request.direction;
    showPracticeView();
    renderQuestion(response.question);
    refreshDailySummary();
  } catch (error) {
    showSetupError(error.message);
  } finally {
    setButtonBusy(elements.startButton, false);
    elements.databaseSource.disabled = false;
  }
}

function readPracticeSettings() {
  const minNumber = Number(elements.minNumber.value);
  const maxNumber = Number(elements.maxNumber.value);
  if (!Number.isInteger(minNumber) || !Number.isInteger(maxNumber)) {
    showSetupError("請輸入有效的番号範圍。");
    return null;
  }
  if (minNumber > maxNumber) {
    showSetupError("起始番号不能大於結束番号。");
    return null;
  }

  return {
    minNumber,
    maxNumber,
    type: elements.vocabularyType.value || null,
    mode: new FormData(elements.setupForm).get("mode"),
    direction: new FormData(elements.setupForm).get("direction")
  };
}

function showPracticeView() {
  elements.historyButton.hidden = true;
  elements.setupView.hidden = true;
  elements.practiceView.hidden = false;
  window.scrollTo({ top: 0, behavior: "smooth" });
}

function renderQuestion(question) {
  state.readyForNext = false;
  state.answerId = null;
  elements.markWrongButton.hidden = true;
  state.mode = question.mode;
  renderQuestionProgress(question);
  elements.questionNumber.textContent = question.number;
  elements.questionPrompt.textContent = question.prompt;
  elements.directionLabel.textContent = state.direction === "JpToCn"
    ? "日文 → 讀音"
    : "中文 → 日文";
  elements.translationLabel.textContent = state.direction === "JpToCn"
    ? "中文"
    : "讀音";

  elements.answerInput.value = "";
  elements.answerInput.disabled = false;
  elements.submitAnswerButton.disabled = false;
  elements.answerFeedback.textContent = "";
  elements.answerFeedback.className = "answer-feedback";
  elements.revealPanel.hidden = true;
  elements.revealButton.hidden = false;
  elements.revealButton.disabled = false;
  elements.toggleChoicesButton.hidden = false;
  elements.nextButton.hidden = true;
  elements.nextButton.disabled = false;
  renderMultipleChoices(question.choices);
  setMultipleChoiceVisibility(false, false);
  elements.answerInput.focus();
}

function renderMultipleChoices(choices) {
  const choiceButtons = choices.map(createMultipleChoiceButton);
  elements.multipleChoiceGrid.replaceChildren(...choiceButtons);
  elements.toggleChoicesButton.disabled = choiceButtons.length === 0;
}

function createMultipleChoiceButton(answer, index) {
  const button = document.createElement("button");
  const number = document.createElement("span");
  const text = document.createElement("span");

  button.type = "button";
  button.className = "answer-choice";
  button.dataset.answer = answer;
  button.dataset.rejected = "false";
  button.setAttribute("aria-label", `${index + 1}：${answer}`);
  number.className = "answer-choice__number";
  number.setAttribute("aria-hidden", "true");
  number.textContent = index + 1;
  text.className = "answer-choice__text";
  text.textContent = answer;
  button.append(number, text);
  button.addEventListener("click", () => submitMultipleChoice(button));
  return button;
}

function submitMultipleChoice(button) {
  if (button.disabled || state.readyForNext || state.requestInFlight)
    return;

  state.selectedChoiceButton = button;
  elements.answerInput.value = button.dataset.answer;
  elements.answerForm.requestSubmit();
}

function toggleMultipleChoices() {
  if (state.readyForNext || state.requestInFlight)
    return;

  setMultipleChoiceVisibility(elements.multipleChoicePanel.hidden, true);
}

function setMultipleChoiceVisibility(visible, shouldFocus = true) {
  const canShow = visible && elements.multipleChoiceGrid.children.length > 0;
  elements.multipleChoicePanel.hidden = !canShow;
  elements.toggleChoicesButton.setAttribute("aria-expanded", String(canShow));
  elements.toggleChoicesButton.textContent = canShow
    ? "隱藏四選一（C）"
    : "顯示四選一（C）";

  if (!shouldFocus)
    return;
  if (canShow)
    focusFirstAvailableChoice();
  else
    elements.answerInput.focus();
}

function focusFirstAvailableChoice() {
  getAvailableChoiceButtons()[0]?.focus();
}

function getChoiceButtons() {
  return [...elements.multipleChoiceGrid.querySelectorAll(".answer-choice")];
}

function getAvailableChoiceButtons() {
  return getChoiceButtons().filter(button => !button.disabled);
}

async function submitAnswer(event) {
  event.preventDefault();
  if (state.composingAnswer || state.readyForNext || state.requestInFlight)
    return;

  const answer = readSubmittedAnswer();
  if (!answer || !beginRequest())
    return;

  const selectedChoiceButton = state.selectedChoiceButton;
  state.selectedChoiceButton = null;
  setAnswerControlsDisabled(true);
  try {
    const result = await fetchJson(sessionUrl("answer"), {
      method: "POST",
      body: JSON.stringify({ answer })
    });
    if (result.isCorrect) {
      showReveal(result);
      return;
    }

    showIncorrectAnswer(selectedChoiceButton);
  } catch (error) {
    showAnswerFeedback(error.message, "wrong");
  } finally {
    finishRequest();
    if (!state.readyForNext)
      setAnswerControlsDisabled(false);
    if (selectedChoiceButton && !state.readyForNext)
      focusFirstAvailableChoice();
  }
}

function readSubmittedAnswer() {
  const answer = elements.answerInput.value.trim();
  if (answer)
    return answer;

  showAnswerFeedback("請先輸入答案，或選擇「不知道」。", "wrong");
  elements.answerInput.focus();
  return null;
}

function showIncorrectAnswer(selectedChoiceButton) {
  showAnswerFeedback("不對，再想一下。", "wrong");
  if (selectedChoiceButton)
    rejectChoice(selectedChoiceButton);
  else
    elements.answerInput.select();
}

async function revealAnswer() {
  if (!beginRequest())
    return;

  setAnswerControlsDisabled(true);
  try {
    const result = await fetchJson(sessionUrl("reveal"), { method: "POST" });
    showReveal(result);
  } catch (error) {
    showAnswerFeedback(error.message, "wrong");
    setAnswerControlsDisabled(false);
  } finally {
    finishRequest();
  }
}

function rejectChoice(button) {
  button.dataset.rejected = "true";
  button.classList.add("answer-choice--rejected");
  button.disabled = true;
  button.setAttribute("aria-label", `${button.getAttribute("aria-label")}，已排除`);
}

function showReveal(result) {
  state.readyForNext = true;
  state.answerId = result.answerId;
  elements.markWrongButton.hidden = result.recordedOutcome !== "Correct";
  refreshDailySummary();
  showRecordedOutcome(result);
  const reveal = result.reveal;
  elements.revealedAnswer.textContent = reveal.answer;
  elements.revealedTranslation.textContent = reveal.translation;
  elements.revealedExample.textContent = reveal.example;
  elements.exampleRow.hidden = !reveal.example;
  const note = reveal.note ?? "";
  renderNote(elements.revealedNote, note);
  elements.noteRow.hidden = !note.trim();
  elements.resultProficiency.textContent = result.progress.proficiency;
  elements.resultNextReview.textContent = formatNextReview(result.progress.nextReview);
  elements.revealPanel.hidden = false;
  elements.answerInput.disabled = true;
  elements.submitAnswerButton.disabled = true;
  elements.revealButton.hidden = true;
  elements.toggleChoicesButton.hidden = true;
  setMultipleChoiceVisibility(false, false);
  elements.nextButton.hidden = false;
  elements.nextButton.focus();
}

function renderNote(container, note) {
  const urls = /(?:https?:\/\/|www\.)[^\s\p{Z}<>"“”‘’「」『』【】〈〉《》（），。、；：！？]+/giu;
  const fragment = document.createDocumentFragment();
  let position = 0;
  for (const match of note.matchAll(urls)) {
    const label = trimNoteUrl(match[0]);
    fragment.append(document.createTextNode(note.slice(position, match.index)));
    let destination;
    try {
      destination = new URL(/^https?:\/\//i.test(label) ? label : `https://${label}`);
    } catch {
      destination = null;
    }
    if (destination && (destination.protocol === "http:" || destination.protocol === "https:")) {
      const link = document.createElement("a");
      link.href = destination.href;
      link.textContent = label;
      link.target = "_blank";
      link.rel = "noopener noreferrer";
      fragment.append(link);
    } else {
      fragment.append(document.createTextNode(label));
    }
    position = match.index + label.length;
  }
  fragment.append(document.createTextNode(note.slice(position)));
  container.replaceChildren(fragment);
}

function trimNoteUrl(text) {
  let url = text.replace(/[.,;:!?]+$/u, "");
  const brackets = { ")": "(", "]": "[", "}": "{" };
  while (url) {
    const closing = url[url.length - 1];
    const opening = brackets[closing];
    if (!opening)
      return url;
    const closingCount = url.split(closing).length - 1;
    const openingCount = url.split(opening).length - 1;
    if (closingCount <= openingCount)
      return url;
    url = url.slice(0, -1).replace(/[.,;:!?]+$/u, "");
  }
  return url;
}

async function markAnswerWrong() {
  if (!state.readyForNext || !state.answerId || elements.markWrongButton.hidden || !beginRequest())
    return;

  elements.nextButton.disabled = true;
  setButtonBusy(elements.markWrongButton, true, "正在修改……");
  try {
    const result = await fetchJson(sessionUrl("mark-wrong"), {
      method: "POST",
      body: JSON.stringify({ answerId: state.answerId })
    });
    showReveal(result);
    showAnswerFeedback("已改為錯誤，本題仍只計一次。", "wrong");
  } catch (error) {
    showAnswerFeedback(error.message, "wrong");
  } finally {
    setButtonBusy(elements.markWrongButton, false);
    elements.nextButton.disabled = false;
    finishRequest();
    if (elements.markWrongButton.hidden)
      elements.nextButton.focus();
  }
}

function renderQuestionProgress(question) {
  const isFullRandom = question.mode === "FullRandom";
  elements.roundProgress.hidden = !isFullRandom;
  elements.positionProgress.hidden = !isFullRandom;
  elements.reviewProgress.hidden = isFullRandom;

  if (isFullRandom) {
    elements.roundNumber.textContent = question.round;
    elements.questionPosition.textContent = question.position;
    elements.questionTotal.textContent = question.total;
    return;
  }

  elements.reviewCandidateCount.textContent = numberFormatter.format(question.total);
}

function showRecordedOutcome(result) {
  if (result.recordedOutcome === "Correct") {
    showAnswerFeedback("答對了，已記錄為正確。", "correct");
    return;
  }

  if (result.isCorrect) {
    showAnswerFeedback("這次答對了；本題依第一次作答記錄為錯誤。", "partial");
    return;
  }

  showAnswerFeedback("已顯示答案，本題記錄為錯誤。", "wrong");
}

function formatNextReview(timestamp) {
  return new Intl.DateTimeFormat("zh-TW", {
    year: "numeric",
    month: "numeric",
    day: "numeric"
  }).format(new Date(timestamp));
}

function showAnswerFeedback(message, tone) {
  elements.answerFeedback.textContent = message;
  elements.answerFeedback.className = `answer-feedback answer-feedback--${tone}`;
}

async function loadNextQuestion() {
  if (!beginRequest())
    return;

  elements.nextButton.disabled = true;
  try {
    const question = await fetchJson(sessionUrl("next"), { method: "POST" });
    renderQuestion(question);
  } catch (error) {
    showAnswerFeedback(error.message, "wrong");
    elements.nextButton.disabled = false;
  } finally {
    finishRequest();
  }
}

async function endPractice() {
  if (!beginRequest())
    return;

  const sessionId = state.sessionId;
  elements.endSessionButton.disabled = true;
  try {
    if (sessionId) {
      await fetchJson(`/api/practice/sessions/${sessionId}`, {
        method: "DELETE"
      });
    }
    state.sessionId = null;
    state.readyForNext = false;
    elements.practiceView.hidden = true;
    elements.setupView.hidden = false;
    elements.historyButton.hidden = false;
    elements.startButton.focus();
    refreshDailySummary();
  } catch (error) {
    showAnswerFeedback(error.message, "wrong");
  } finally {
    finishRequest();
    elements.endSessionButton.disabled = false;
  }
}

function sessionUrl(action) {
  return `/api/practice/sessions/${state.sessionId}/${action}`;
}

function setAnswerControlsDisabled(disabled) {
  elements.answerInput.disabled = disabled;
  elements.submitAnswerButton.disabled = disabled;
  elements.revealButton.disabled = disabled;
  elements.toggleChoicesButton.disabled = disabled;
  getChoiceButtons().forEach(button => {
    button.disabled = disabled || button.dataset.rejected === "true";
  });
}

function beginRequest() {
  if (state.requestInFlight)
    return false;
  state.requestInFlight = true;
  elements.markWrongButton.disabled = true;
  elements.endSessionButton.disabled = true;
  return true;
}

function finishRequest() {
  state.requestInFlight = false;
  elements.markWrongButton.disabled = false;
  elements.endSessionButton.disabled = false;
}

function setButtonBusy(button, busy, busyText = "處理中……") {
  if (busy) {
    button.dataset.originalText = button.textContent;
    button.textContent = busyText;
    button.disabled = true;
    return;
  }

  button.textContent = button.dataset.originalText || button.textContent;
  button.disabled = false;
}

function showSetupError(message) {
  elements.setupError.textContent = message;
  elements.setupError.hidden = false;
}

function hideSetupError() {
  elements.setupError.hidden = true;
  elements.setupError.textContent = "";
}

function updateStartButtonLabel() {
  const mode = new FormData(elements.setupForm).get("mode");
  elements.startButton.textContent = mode === "Proficiency"
    ? "開始熟練度複習"
    : "開始完全隨機練習";
}

function abandonSessionOnPageHide() {
  const sessionId = state.sessionId;
  if (!sessionId)
    return;

  state.sessionId = null;
  fetchJson(`/api/practice/sessions/${sessionId}`, {
    method: "DELETE",
    keepalive: true
  }).catch(() => null);
}

function setUpVocabularyUpload() {
  const dialog = document.querySelector("#vocabularyUploadDialog");
  const form = document.querySelector("#vocabularyUploadForm");
  const fileInput = document.querySelector("#vocabularyCsv");
  const previewButton = document.querySelector("#previewVocabularyUpload");
  const applyButton = document.querySelector("#applyVocabularyUpload");
  const closeButton = document.querySelector("#closeVocabularyUpload");
  const status = document.querySelector("#vocabularyUploadStatus");
  const errorMessage = document.querySelector("#vocabularyUploadError");
  const changes = document.querySelector("#vocabularyUploadChanges");
  let previewId = null;
  let busy = false;

  function setBusy(value) {
    busy = value;
    fileInput.disabled = value;
    previewButton.disabled = value;
    applyButton.disabled = value || !previewId;
    closeButton.disabled = value;
  }

  function resetPreview() {
    previewId = null;
    applyButton.disabled = true;
    status.textContent = "";
    errorMessage.hidden = true;
    changes.replaceChildren();
  }

  function showError(error) {
    status.textContent = "";
    errorMessage.textContent = error.message;
    errorMessage.hidden = false;
  }

  document.querySelector("#openVocabularyUpload").addEventListener("click", () => {
    form.reset();
    resetPreview();
    dialog.showModal();
  });
  closeButton.addEventListener("click", () => dialog.close());
  dialog.addEventListener("cancel", event => {
    if (busy)
      event.preventDefault();
  });
  fileInput.addEventListener("change", resetPreview);

  form.addEventListener("submit", async event => {
    event.preventDefault();
    const file = fileInput.files[0];
    if (busy || !file)
      return;

    resetPreview();
    setBusy(true);
    status.textContent = "正在比對三個資料庫…";
    try {
      const preview = await fetchJson("/api/vocabulary/import/preview", {
        method: "POST",
        headers: { "Content-Type": "application/octet-stream" },
        body: file
      });
      for (const database of preview.databases) {
        const row = document.createElement("li");
        row.textContent = `${database.name}：新增 ${database.addedCount} 筆，更新 ${database.updatedCount} 筆`;
        changes.append(row);
      }
      previewId = preview.hasChanges ? preview.previewId : null;
      status.textContent = preview.hasChanges
        ? `CSV 共 ${preview.csvRecordCount} 筆。確認後會先同步兩份本機資料庫，再同步 Turso。`
        : `CSV 共 ${preview.csvRecordCount} 筆。三個資料庫均已同步。`;
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  });

  applyButton.addEventListener("click", async () => {
    if (busy || !previewId)
      return;

    const request = { previewId };
    previewId = null;
    setBusy(true);
    status.textContent = "正在匯入單字並同步 Turso…";
    try {
      const result = await fetchJson("/api/vocabulary/import/apply", {
        method: "POST",
        body: JSON.stringify(request)
      });
      status.textContent = result.backupDirectory
        ? `三個資料庫已同步。本機備份位置：${result.backupDirectory}`
        : "三個資料庫已同步。";
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
      if (state.databaseSource)
        await selectDatabase(state.databaseSource);
    }
  });
}

function setUpPracticeHistory() {
  const view = document.querySelector("#historyView");
  const back = document.querySelector("#closePracticeHistory");
  const entries = document.querySelector("#historyEntries");
  const status = document.querySelector("#historyStatus");
  const errorMessage = document.querySelector("#historyError");
  const retry = document.querySelector("#retryPracticeHistory");
  const more = document.querySelector("#loadMorePracticeHistory");
  const sourceLabel = document.querySelector("#historyDatabaseName");
  const count = document.querySelector("#historyTodayCount");
  const correct = document.querySelector("#historyTodayCorrect");
  const wrong = document.querySelector("#historyTodayWrong");
  const dateFormatter = new Intl.DateTimeFormat("zh-TW", { year: "numeric", month: "numeric", day: "numeric" });
  const timeFormatter = new Intl.DateTimeFormat("zh-TW", { hour: "2-digit", minute: "2-digit", hour12: false });
  const history = {
    open: false, busy: false, request: 0, controller: null,
    source: null, range: null, cursor: null, count: 0, scrollY: 0
  };

  function textElement(tag, text, className) {
    const element = document.createElement(tag);
    element.textContent = text;
    if (className)
      element.className = className;
    return element;
  }

  function appendEntries(rows) {
    let firstSummary = null;
    const today = new Date();
    const yesterday = new Date(today.getFullYear(), today.getMonth(), today.getDate() - 1);
    for (const row of rows) {
      const date = new Date(row.answeredAt);
      const day = date.toDateString();
      let group = entries.lastElementChild;
      if (!group || group.dataset.day !== day) {
        group = document.createElement("section");
        group.dataset.day = day;
        const heading = document.createElement("div");
        heading.className = "history-date-heading";
        const label = day === today.toDateString() ? "今天"
          : day === yesterday.toDateString() ? "昨天" : dateFormatter.format(date);
        heading.append(textElement("h2", label));
        if (label === "今天" || label === "昨天") {
          const calendarDate = textElement("time", dateFormatter.format(date));
          calendarDate.dateTime = date.toISOString();
          heading.append(calendarDate);
        }
        group.append(heading);
        entries.append(group);
      }
      const record = document.createElement("details");
      record.className = "history-record";
      const summary = document.createElement("summary");
      const word = document.createElement("div");
      word.append(textElement("h3", row.word?.trim() ? row.word : `番号 ${row.number}`));
      if (row.word?.trim())
        word.append(textElement("p", `番号 ${row.number}`, "history-record-number"));
      const direction = { JpToCn: "日文 → 讀音", CnToJp: "中文 → 日文" }[row.direction];
      const metadata = [row.reading, direction].filter(part => part?.trim()).join(" · ");
      word.append(textElement("p", metadata || "出題方向未記錄", "history-word-meta"));
      const result = document.createElement("div");
      result.className = `history-record-result${row.isCorrect ? "" : " is-wrong"}`;
      result.append(textElement("strong", row.isCorrect ? "答對" : "答錯"));
      const time = textElement("time", timeFormatter.format(date));
      time.dateTime = row.answeredAt;
      result.append(time);
      summary.append(word, result);
      const meaning = row.word?.trim() ? row.translation : "目前題庫找不到這個單字。";
      record.append(summary, textElement("p", meaning || "單字釋義未記錄。", "history-record-meaning"));
      group.append(record);
      firstSummary ??= summary;
    }
    return firstSummary;
  }

  async function load(reset = false) {
    if (!history.open || history.busy)
      return;
    reset ||= history.range?.start !== getTodayRange().start;
    if (reset) {
      history.range = getTodayRange();
      history.cursor = null;
      history.count = 0;
      entries.replaceChildren();
      count.textContent = correct.textContent = wrong.textContent = "—";
    }
    history.busy = true;
    const request = ++history.request;
    const controller = new AbortController();
    history.controller = controller;
    errorMessage.hidden = retry.hidden = true;
    more.hidden = true;
    status.textContent = "正在載入練習紀錄…";
    const query = new URLSearchParams(history.range);
    if (history.cursor) {
      query.set("before", history.cursor.answeredAt);
      query.set("beforeId", history.cursor.id);
    }
    let reloadForNewDay = false;
    try {
      const page = await fetchJson(`/api/practice/history?${query}`, {
        cache: "no-store",
        signal: controller.signal,
        headers: { "X-WordGame-Database": history.source }
      });
      if (request !== history.request || !history.open || history.source !== state.databaseSource)
        return;
      if (history.range.start !== getTodayRange().start) {
        reloadForNewDay = true;
        return;
      }
      const firstNewRecord = appendEntries(page.entries);
      history.count += page.entries.length;
      history.cursor = page.nextCursor;
      if (page.today) {
        count.textContent = numberFormatter.format(page.today.completedQuestions);
        correct.textContent = numberFormatter.format(page.today.correctAnswers);
        wrong.textContent = numberFormatter.format(page.today.wrongAnswers);
        elements.todayPracticeCount.textContent = numberFormatter.format(page.today.completedQuestions);
      }
      status.textContent = history.count ? "" : "還沒有練習紀錄，完成作答後就會出現在這裡。";
      more.hidden = !history.cursor;
      if (!reset && firstNewRecord)
        firstNewRecord.focus({ preventScroll: true });
    } catch (error) {
      if (request !== history.request || !history.open || error.name === "AbortError")
        return;
      status.textContent = "";
      errorMessage.textContent = error.message;
      errorMessage.hidden = retry.hidden = false;
    } finally {
      if (request === history.request) {
        history.busy = false;
        history.controller = null;
        if (reloadForNewDay)
          load(true);
      }
    }
  }

  function close(restoreFocus = true) {
    if (!history.open)
      return;
    history.request++;
    history.controller?.abort();
    history.open = history.busy = false;
    view.hidden = true;
    elements.setupView.hidden = false;
    elements.historyButton.hidden = false;
    elements.todayPracticeSummary.hidden = false;
    if (restoreFocus) {
      elements.historyButton.focus({ preventScroll: true });
      window.scrollTo(0, history.scrollY);
    }
  }

  elements.historyButton.addEventListener("click", () => {
    if (!state.databaseSource || state.sessionId || elements.databaseSource.disabled || history.open)
      return;
    history.open = true;
    history.source = state.databaseSource;
    history.scrollY = window.scrollY;
    sourceLabel.textContent = databaseLabels[history.source];
    elements.setupView.hidden = true;
    elements.historyButton.hidden = true;
    elements.todayPracticeSummary.hidden = true;
    view.hidden = false;
    window.scrollTo(0, 0);
    back.focus({ preventScroll: true });
    load(true);
  });
  back.addEventListener("click", () => close());
  retry.addEventListener("click", () => load(history.count === 0));
  more.addEventListener("click", () => load());
  return {
    close,
    refreshForNewDay() {
      if (history.open && !history.busy && history.range?.start !== getTodayRange().start)
        load(true);
    }
  };
}

const practiceHistory = setUpPracticeHistory();
setUpVocabularyUpload();
elements.setupForm.addEventListener("submit", startPractice);
elements.databaseSource.addEventListener("change", () => selectDatabase(elements.databaseSource.value));
elements.answerForm.addEventListener("submit", submitAnswer);
elements.answerInput.addEventListener("compositionstart", () => {
  state.composingAnswer = true;
});
elements.answerInput.addEventListener("compositionend", () => {
  state.composingAnswer = false;
});
elements.revealButton.addEventListener("click", revealAnswer);
elements.markWrongButton.addEventListener("click", markAnswerWrong);
elements.toggleChoicesButton.addEventListener("click", toggleMultipleChoices);
elements.nextButton.addEventListener("click", loadNextQuestion);
elements.endSessionButton.addEventListener("click", endPractice);
document.querySelectorAll('input[name="mode"]').forEach(input => {
  input.addEventListener("change", updateStartButtonLabel);
});
document.addEventListener("keydown", handleKeyboardShortcut);
window.addEventListener("pagehide", abandonSessionOnPageHide);
window.addEventListener("focus", refreshDailySummary);
document.addEventListener("visibilitychange", () => {
  if (!document.hidden)
    refreshDailySummary();
});
window.setInterval(() => {
  if (!document.hidden)
    refreshDailySummary();
}, 60_000);

function handleKeyboardShortcut(event) {
  if (event.repeat || state.composingAnswer)
    return;

  if (event.key === "Enter") {
    handleEnterShortcut(event);
    return;
  }

  if (elements.practiceView.hidden || state.readyForNext || state.requestInFlight)
    return;

  if (tryHideMultipleChoices(event))
    return;

  if (isEditableElement(event.target))
    return;

  if (tryToggleMultipleChoices(event))
    return;

  if (elements.multipleChoicePanel.hidden)
    return;

  if (trySelectMultipleChoice(event))
    return;

  tryMoveChoiceFocus(event);
}

function tryHideMultipleChoices(event) {
  if (event.key !== "Escape" || elements.multipleChoicePanel.hidden)
    return false;

  event.preventDefault();
  setMultipleChoiceVisibility(false, true);
  return true;
}

function tryToggleMultipleChoices(event) {
  if (event.key.toLowerCase() !== "c")
    return false;

  event.preventDefault();
  toggleMultipleChoices();
  return true;
}

function trySelectMultipleChoice(event) {
  if (!/^[1-4]$/.test(event.key))
    return false;

  event.preventDefault();
  getChoiceButtons()[Number(event.key) - 1]?.click();
  return true;
}

function tryMoveChoiceFocus(event) {
  const arrowKeys = ["ArrowLeft", "ArrowUp", "ArrowRight", "ArrowDown"];
  if (!arrowKeys.includes(event.key))
    return false;

  event.preventDefault();
  moveChoiceFocus(event.key);
  return true;
}

function handleEnterShortcut(event) {
  if (state.requestInFlight)
    return;

  if (state.readyForNext) {
    event.preventDefault();
    if (!elements.nextButton.disabled)
      loadNextQuestion();
    return;
  }

  if (!elements.practiceView.hidden && document.activeElement === elements.answerInput) {
    event.preventDefault();
    elements.answerForm.requestSubmit();
  }
}

function isEditableElement(target) {
  return target instanceof HTMLInputElement
    || target instanceof HTMLTextAreaElement
    || target instanceof HTMLSelectElement;
}

function moveChoiceFocus(key) {
  const buttons = getAvailableChoiceButtons();
  if (buttons.length === 0)
    return;

  const currentIndex = buttons.indexOf(document.activeElement);
  const direction = key === "ArrowLeft" || key === "ArrowUp" ? -1 : 1;
  const nextIndex = currentIndex < 0
    ? 0
    : (currentIndex + direction + buttons.length) % buttons.length;
  buttons[nextIndex].focus();
}

initialize();
