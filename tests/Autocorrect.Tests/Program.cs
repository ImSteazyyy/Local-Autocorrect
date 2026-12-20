using System.Diagnostics;
using Autocorrect.Core;

var dictDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dictionaries"));
if (!Directory.Exists(dictDir))
{
    dictDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "dictionaries"));
}

var config = new AppConfig();
var swLoad = Stopwatch.StartNew();
var engine = new AutocorrectEngine(config, dictDir);
swLoad.Stop();

Console.WriteLine($"Dizionari caricati in {swLoad.ElapsedMilliseconds} ms (IT: {engine.ItalianWordCount}, EN: {engine.EnglishWordCount})");

int passed = 0;
int failed = 0;

void AssertEqual(string expected, string actual, string testName)
{
    if (string.Equals(expected, actual, StringComparison.Ordinal))
    {
        passed++;
    }
    else
    {
        failed++;
        Console.Error.WriteLine($"[FAIL] {testName}: atteso '{expected}', ottenuto '{actual}'");
    }
}

void AssertTrue(bool cond, string testName)
{
    if (cond)
    {
        passed++;
    }
    else
    {
        failed++;
        Console.Error.WriteLine($"[FAIL] {testName}: condizione falsa");
    }
}

// 1. Correzioni italiane
AssertEqual("perché", engine.Evaluate("perche").CorrectedWord, "IT accento perche");
AssertEqual("più", engine.Evaluate("piu").CorrectedWord, "IT accento piu");
AssertEqual("città", engine.Evaluate("citta").CorrectedWord, "IT accento citta");
AssertEqual("è", engine.Evaluate("e'").CorrectedWord, "IT apostrofo e'");
AssertEqual("purtroppo", engine.Evaluate("pultroppo").CorrectedWord, "IT refuso pultroppo");
AssertEqual("sempre", engine.Evaluate("semrpe").CorrectedWord, "IT trasposizione semrpe");
AssertEqual("correggere", engine.Evaluate("corregere").CorrectedWord, "IT verbo corregere");

// 2. Correzioni inglesi
AssertEqual("the", engine.Evaluate("teh").CorrectedWord, "EN trasposizione teh");
AssertEqual("don't", engine.Evaluate("dont").CorrectedWord, "EN contrazione dont");
AssertEqual("receive", engine.Evaluate("recieve").CorrectedWord, "EN refuso recieve");
AssertEqual("definitely", engine.Evaluate("definately").CorrectedWord, "EN refuso definately");
AssertEqual("with", engine.Evaluate("wiht").CorrectedWord, "EN trasposizione wiht");

// 3. Maiuscole preservate
AssertEqual("Perché", engine.Evaluate("Perche").CorrectedWord, "Casing TitleCase IT");
AssertEqual("PERCHÉ", engine.Evaluate("PERCHE").CorrectedWord, "Casing UPPER IT");
AssertEqual("The", engine.Evaluate("Teh").CorrectedWord, "Casing TitleCase EN");
AssertEqual("THE", engine.Evaluate("TEH").CorrectedWord, "Casing UPPER EN");

// 4. Frasi miste IT + EN tecnico (zero falsi positivi)
string[] validMixed = ["ciao", "server", "deploy", "commit", "build", "merge", "branch", "si", "e", "a", "da", "ill", "apposto", "cache", "thread", "hook", "update"];
foreach (var w in validMixed)
{
    var r = engine.Evaluate(w);
    AssertTrue(!r.ShouldCorrect, $"Mixed valid word '{w}' non va corretta (era: {r.CorrectedWord}, reason: {r.Reason})");
}

// 5. Dizionario personale di default (mai correggere)
AssertTrue(config.PersonalIgnoreWords.Count == 0, "La build pubblica parte con un dizionario personale vuoto");
foreach (string word in new[] { "Progetto-Esempio", "Gruppo Demo", "DevStudio", "Antigravity" })
    engine.AddPersonalIgnoreWord(word);
string[] personalDefault = ["Progetto-Esempio", "Gruppo", "Demo", "DevStudio", "Antigravity"];
foreach (var w in personalDefault)
{
    var r = engine.Evaluate(w);
    AssertTrue(!r.ShouldCorrect, $"Personal ignore '{w}' non va corretta");
}

// 6. Token tecnici (URL, path, numeri, camelCase, snake_case, acronimi)
string[] techTokens = ["https://example.com", "C:\\dev\\test", "user_name", "myVar", "MyClass", "iPhone", "eBay", "GitHub", "test123", "v2", "API", "CPU", "JSON", "foo-bar"];
foreach (var t in techTokens)
{
    var r = engine.Evaluate(t);
    AssertTrue(!r.ShouldCorrect, $"Tech token '{t}' non va corretto (era: {r.CorrectedWord})");
}

// 7. Sostituzioni personalizzate e aggiunta dinamica
config.CustomReplacements["xke"] = "perché";
AssertEqual("perché", engine.Evaluate("xke").CorrectedWord, "Custom replacement xke");
engine.AddPersonalIgnoreWord("blabla");
AssertTrue(!engine.Evaluate("blabla").ShouldCorrect, "Added personal ignore blabla");

// 8. Esclusioni app e categorie
AssertTrue(ExclusionManager.IsExcluded("pwsh", false, config), "Exclude terminal pwsh");
AssertTrue(ExclusionManager.IsExcluded("Code.exe", false, config), "Exclude editor Code.exe");
AssertTrue(ExclusionManager.IsExcluded("bitwarden", false, config), "Exclude password manager bitwarden");
AssertTrue(ExclusionManager.IsExcluded("eldenring", true, config), "Exclude fullscreen game");
AssertTrue(!ExclusionManager.IsExcluded("notepad", false, config), "Allow notepad");
AssertTrue(!ExclusionManager.IsExcluded("Discord", false, config), "Allow Discord");
config.ExcludedProcesses.Add("obs64");
AssertTrue(ExclusionManager.IsExcluded("obs64.exe", false, config), "Exclude custom obs64.exe");

// 9. Benchmark prestazioni Fase 1 (1000 valutazioni)
string[] sample = ["ciao", "perche", "teh", "server", "semrpe", "dont", "myVar", "Discord", "recieve", "deploy"];
var swPerf = Stopwatch.StartNew();
for (int i = 0; i < 1000; i++)
{
    engine.Evaluate(sample[i % sample.Length]);
}
swPerf.Stop();
Console.WriteLine($"Benchmark Fase 1 (1000 valutazioni): {swPerf.ElapsedMilliseconds} ms ({swPerf.Elapsed.TotalMilliseconds / 1000.0:F4} ms/parola)");
AssertTrue(swPerf.ElapsedMilliseconds < 250, "Performance 1000 valutazioni < 250ms");

// 10. Test Fase 2A: Predizione parole
AssertTrue(engine.Predict("a").Count == 0, "Predizione disattiva sotto 2 caratteri");
AssertTrue(engine.Predict("user_").Count == 0, "Predizione disattiva su token tecnico user_");
AssertTrue(engine.Predict("myV").Count == 0, "Predizione disattiva su camelCase myV");

var predIt = engine.Predict("probl");
AssertTrue(predIt.Count > 0 && predIt.All(p => p.StartsWith("probl", StringComparison.OrdinalIgnoreCase)), "Predizione IT prefisso esatto probl");
AssertTrue(!predIt.Contains("probe", StringComparer.OrdinalIgnoreCase), "Predizione probl non propone probe");
AssertTrue(!engine.Evaluate("probl").ShouldCorrect, "Autocorrect probl non deve trasformarlo in probe");

// Simula contesto italiano recente prima di 'defin' e 'probl'
engine.Evaluate("questo");
engine.Evaluate("è");
engine.Evaluate("un");

var predProblIt = engine.Predict("probl");
AssertTrue(predProblIt.Count > 0 && (predProblIt[0] is "problema" or "problemi"), $"Predizione probl in contesto IT: {string.Join(", ", predProblIt)}");

var predDefinIt = engine.Predict("defin");
AssertTrue(predDefinIt.Count > 0 && predDefinIt[0] != "define" && predDefinIt[0].StartsWith("defin", StringComparison.OrdinalIgnoreCase),
    $"Predizione defin in contesto IT prima di define: {string.Join(", ", predDefinIt)}");
AssertTrue(!engine.Evaluate("defin").ShouldCorrect, "Autocorrect defin in contesto IT non deve diventare define");

var predPersonal = engine.Predict("antig");
AssertTrue(predPersonal.Count > 0 && predPersonal[0] == "Antigravity", "Predizione prioritaria dizionario personale Antigravity");

var predCased = engine.Predict("Antig");
AssertTrue(predCased.Count > 0 && predCased[0] == "Antigravity", "Predizione preserva casing personalizzato");

// Apprendimento da parola aggiunta / correzione annullata
engine.AddPersonalIgnoreWord("chillverso");
engine.RecordUndoneWord("chillverso");
var predLearned = engine.Predict("chillve");
AssertTrue(predLearned.Contains("chillverso"), "Predizione include parola appresa da dizionario/undo");

// Rispetto limite suggerimenti 1..3 e toggle on/off
config.PredictionMaxSuggestions = 2;
AssertTrue(engine.Predict("co").Count <= 2, "Rispetto limite 2 suggerimenti");
config.PredictionMaxSuggestions = 3;
config.PredictionEnabled = false;
AssertTrue(engine.Predict("probl").Count == 0, "Predizione spenta non restituisce suggerimenti");
config.PredictionEnabled = true;

// Rispetto lingua solo Italiano vs solo Inglese
config.LanguageMode = LanguageMode.EnglishOnly;
var predOnlyEn = engine.Predict("definitely".Substring(0, 5));
AssertTrue(predOnlyEn.Count > 0, "Predizione EnglishOnly attiva");
config.LanguageMode = LanguageMode.AutoItEn;

// Benchmark predizione 1000 tasti
string[] prefixes = ["co", "pro", "probl", "defin", "antig", "se", "serv", "in", "inte", "ch"];
var swPred = Stopwatch.StartNew();
for (int i = 0; i < 1000; i++)
{
    engine.Predict(prefixes[i % prefixes.Length]);
}
swPred.Stop();
long managedBytes = GC.GetTotalMemory(true);
long workingSetMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
Console.WriteLine($"Benchmark Fase 2A (1000 predizioni): {swPred.ElapsedMilliseconds} ms ({swPred.Elapsed.TotalMilliseconds / 1000.0:F4} ms/tasto)");
Console.WriteLine($"Memoria processo: WorkingSet ~{workingSetMb} MB, ManagedHeap ~{managedBytes / (1024 * 1024)} MB");
AssertTrue(swPred.ElapsedMilliseconds < 250, "Performance 1000 predizioni < 250ms");

// 11. Test Fase 2B: Riscrittura IA locale (logica, sicurezza endpoint, lingua, prompt, fallback)
AssertTrue(LocalRewriteService.IsLoopbackEndpoint("http://127.0.0.1:11434"), "Loopback 127.0.0.1 consentito");
AssertTrue(LocalRewriteService.IsLoopbackEndpoint("http://localhost:11434"), "Loopback localhost consentito");
AssertTrue(!LocalRewriteService.IsLoopbackEndpoint("https://api.openai.com"), "Endpoint esterno rifiutato");
AssertTrue(!LocalRewriteService.IsLoopbackEndpoint("http://192.168.1.50:11434"), "Endpoint LAN non loopback rifiutato");

var rewriteSvc = new LocalRewriteService(engine);
AssertEqual("it", rewriteSvc.DetectTextLanguage("Ciao ragazzi, questo e un messaggio di prova per controllare il testo", LanguageMode.AutoItEn), "DetectTextLanguage IT");
AssertEqual("en", rewriteSvc.DetectTextLanguage("Hello team, this is a quick message to check the grammar", LanguageMode.AutoItEn), "DetectTextLanguage EN");

var emptyResp = rewriteSvc.RewriteAsync("   ", RewriteMode.FixGrammar, config).GetAwaiter().GetResult();
AssertTrue(!emptyResp.Success && emptyResp.ErrorMessage is not null, "Selezione vuota non modifica nulla");

var promptIt = LocalRewriteService.BuildPrompt("ciao Progetto-Esempio e Antigravity", RewriteMode.FixGrammar, "it", config.PersonalIgnoreWords);
AssertTrue(promptIt.Contains("Progetto-Esempio") && promptIt.Contains("Antigravity") && promptIt.Contains("Italian"), "Prompt preserva parole protette e lingua");

var badEndpointCfg = new AppConfig { RewriteEndpoint = "https://example.com" };
var badEpResp = rewriteSvc.RewriteAsync("ciao mondo", RewriteMode.FixGrammar, badEndpointCfg).GetAwaiter().GetResult();
AssertTrue(!badEpResp.Success, "Endpoint esterno bloccato anche in RewriteAsync");

var missingModelCfg = new AppConfig { RewriteEndpoint = "http://127.0.0.1:11434", RewriteModel = "modello-inesistente-xyz" };
var missingResp = rewriteSvc.RewriteAsync("ciao mondo", RewriteMode.FixGrammar, missingModelCfg).GetAwaiter().GetResult();
AssertTrue(!missingResp.Success && !string.IsNullOrWhiteSpace(missingResp.ErrorMessage), "Ollama/modello assente restituisce messaggio chiaro");
AssertEqual("perché", engine.Evaluate("perche").CorrectedWord, "Autocorrect attivo anche se modello IA assente");
AssertTrue(engine.Predict("probl").Count > 0, "Predizione attiva anche se modello IA assente");

// 12. Test Fase 3: Sincronizzazione cifrata opzionale
var tempSyncDir = Path.Combine(Path.GetTempPath(), "autocorrect_sync_test_" + Guid.NewGuid().ToString("N"));
var tempBackupDir = Path.Combine(tempSyncDir, "backups");
Directory.CreateDirectory(tempSyncDir);
try
{
    var syncCfg1 = new AppConfig();
    syncCfg1.PersonalIgnoreWords.Add("ParolaLocale1");
    syncCfg1.PersonalWordWeights["ParolaLocale1"] = 3;
    syncCfg1.CustomReplacements["cmq"] = "comunque";
    syncCfg1.ExcludedProcesses.Add("test-app");

    var syncJson = System.Text.Json.JsonSerializer.Serialize(SyncService.ExtractPayload(syncCfg1));
    AssertTrue(!syncJson.Contains("ParolaLocale1") && !syncJson.Contains("PersonalIgnoreWords") &&
        !syncJson.Contains("PersonalWordWeights") && !syncJson.Contains("CustomReplacements"),
        "Il payload non contiene parole, pesi o sostituzioni personali");

    string exportFile = Path.Combine(tempSyncDir, "manual_export.enc");
    var expRes = SyncService.ExportToFile(syncCfg1, exportFile, "passphrase-sicura-123");
    AssertTrue(expRes.Success && File.Exists(exportFile), "Export cifrato riuscito");

    string rawEncrypted = File.ReadAllText(exportFile);
    AssertTrue(!rawEncrypted.Contains("ParolaLocale1") && !rawEncrypted.Contains("passphrase-sicura-123") && !rawEncrypted.Contains("127.0.0.1"),
        "File cifrato non contiene testo, passphrase o endpoint in chiaro");

    var wrongPassRes = SyncService.ImportFromFile(new AppConfig(), exportFile, "passphrase-sbagliata", tempBackupDir);
    AssertTrue(!wrongPassRes.Success, "Import con passphrase errata rifiutato");

    var syncCfg2 = new AppConfig();
    syncCfg2.PersonalIgnoreWords.Add("ParolaLocale2");
    var okImportRes = SyncService.ImportFromFile(syncCfg2, exportFile, "passphrase-sicura-123", tempBackupDir);
    AssertTrue(okImportRes.Success && okImportRes.ConfigModified && okImportRes.BackupFilePath is not null, "Import con passphrase corretta e backup creato");
    AssertTrue(!syncCfg2.PersonalIgnoreWords.Contains("ParolaLocale1") && syncCfg2.PersonalIgnoreWords.Contains("ParolaLocale2"),
        "Import mantiene soltanto le parole locali");
    AssertTrue(!syncCfg2.PersonalWordWeights.ContainsKey("ParolaLocale1") && !syncCfg2.CustomReplacements.ContainsKey("cmq"),
        "Import non aggiunge pesi o sostituzioni personali");
    AssertTrue(syncCfg2.ExcludedProcesses.Contains("test-app"), "Import sincronizza le esclusioni");

    // Annullamento import tramite backup
    AssertTrue(SyncService.RestoreBackup(okImportRes.BackupFilePath!, syncCfg2), "Ripristino backup riuscito");
    AssertTrue(!syncCfg2.PersonalIgnoreWords.Contains("ParolaLocale1") && syncCfg2.PersonalIgnoreWords.Contains("ParolaLocale2"),
        "Backup ripristina esattamente stato precedente");

    // Sync cartella: mancanza cartella/passphrase
    var missingFolderRes = SyncService.SyncWithFolder(new AppConfig(), "pass1234", tempBackupDir);
    AssertTrue(!missingFolderRes.Success, "Sync senza cartella rifiutata");

    // Prima sync -> Seconda sync senza modifiche -> Conflitto
    string folderSync = Path.Combine(tempSyncDir, "shared_folder");
    Directory.CreateDirectory(folderSync);
    syncCfg1.SyncFolderPath = folderSync;
    var firstSync = SyncService.SyncWithFolder(syncCfg1, "pass-test-2026", tempBackupDir);
    AssertTrue(firstSync.Success && syncCfg1.LastSyncUtc is not null, "Prima sync cartella riuscita");

    var secondSync = SyncService.SyncWithFolder(syncCfg1, "pass-test-2026", tempBackupDir);
    AssertTrue(secondSync.Success && !secondSync.ConfigModified, "Seconda sync senza modifiche non altera config");

    // Simula modifica remota con timestamp più recente
    var remoteCfg = new AppConfig { ConfigUpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
    remoteCfg.ExcludedProcesses.Add("steam");
    SyncService.ExportToFile(remoteCfg, Path.Combine(folderSync, SyncService.DefaultSyncFileName), "pass-test-2026");

    var conflictSync = SyncService.SyncWithFolder(syncCfg1, "pass-test-2026", tempBackupDir);
    AssertTrue(conflictSync.Success && conflictSync.ConfigModified && conflictSync.BackupFilePath is not null, "Sync conflitto unita con backup");
    AssertTrue(syncCfg1.PersonalIgnoreWords.Contains("ParolaLocale1") && syncCfg1.CustomReplacements.ContainsKey("cmq"),
        "Sync preserva il dizionario locale");
    AssertTrue(syncCfg1.ExcludedProcesses.Contains("steam"), "Sync unisce le esclusioni");

    var oldPayload = new SyncPayload { PersonalIgnoreWords = ["ParolaRemota"],
        PersonalWordWeights = new() { ["ParolaRemota"] = 5 },
        CustomReplacements = new() { ["brb"] = "torno subito" },
        ExcludedProcesses = ["vecchia-app"] };
    var oldFile = Path.Combine(folderSync, SyncService.DefaultSyncFileName);
    var oldContents = SyncService.EncryptPayload(oldPayload, "pass-test-2026");
    File.WriteAllText(oldFile, oldContents);
    var legacySync = SyncService.SyncWithFolder(syncCfg1, "pass-test-2026", tempBackupDir);
    AssertTrue(!legacySync.Success && File.ReadAllText(oldFile) == oldContents,
        "Sync segnala file precedenti con dati personali senza modificarli");
    var legacyImport = SyncService.ImportFromFile(syncCfg1, oldFile, "pass-test-2026", tempBackupDir);
    AssertTrue(legacyImport.Success && !syncCfg1.PersonalIgnoreWords.Contains("ParolaRemota") &&
        !syncCfg1.PersonalWordWeights.ContainsKey("ParolaRemota") && !syncCfg1.CustomReplacements.ContainsKey("brb"),
        "Import precedente ignora dati personali e conserva quelli locali");
}
finally
{
    if (Directory.Exists(tempSyncDir))
        Directory.Delete(tempSyncDir, recursive: true);
}

// 13. Test Premium 1: CaretPositionResolver (multi-monitor, coordinate negative, sopra/sotto, fallback)
var monPrimary = new RectPx(0, 0, 1920, 1040);
var posNormal = CaretPositionResolver.ResolveOverlayPosition(
    new RectPx(400, 300, 402, 320), new RectPx(200, 250, 800, 400), new RectPx(100, 100, 1200, 800), monPrimary, 220, 34);
AssertTrue(posNormal.X == 400 && posNormal.Y == 326, $"Caret normale sotto: {posNormal}");

var posBottom = CaretPositionResolver.ResolveOverlayPosition(
    new RectPx(400, 1005, 402, 1025), default, new RectPx(100, 100, 1200, 1040), monPrimary, 220, 34);
AssertTrue(posBottom.Y < 1005, $"Caret vicino bordo inferiore va sopra: {posBottom}");

var monLeftNeg = new RectPx(-1920, 0, 0, 1040);
var posNeg = CaretPositionResolver.ResolveOverlayPosition(
    new RectPx(-150, 200, -148, 220), default, default, monLeftNeg, 220, 34);
AssertTrue(posNeg.X <= -224 && posNeg.X >= -1916 && posNeg.Y == 226, $"Multi-monitor coordinate negative clampate: {posNeg}");

var posFieldFallback = CaretPositionResolver.ResolveOverlayPosition(
    default, new RectPx(300, 500, 900, 540), new RectPx(100, 100, 1200, 800), monPrimary, 220, 34);
AssertTrue(posFieldFallback.X == 310 && posFieldFallback.Y == 546, $"Fallback fieldRect reale: {posFieldFallback}");

var posElectronFallback = CaretPositionResolver.ResolveOverlayPosition(
    default, default, new RectPx(100, 100, 1100, 900), monPrimary, 220, 34);
AssertTrue(posElectronFallback.X == 490 && posElectronFallback.Y == 782, $"Fallback Electron finestra: {posElectronFallback}");

// 14. Test Premium 2: Predizione prossima parola dopo spazio
var nextIt = engine.PredictNextWord("buon");
AssertTrue(nextIt.Count > 0 && nextIt[0] == "giorno", $"NextWord IT buon -> {string.Join(", ", nextIt)}");

var nextEn = engine.PredictNextWord("thank");
AssertTrue(nextEn.Count == 1 && nextEn[0] == "you", "NextWord EN thank -> you");

var nextNone = engine.PredictNextWord("xyzparolacasuale");
AssertTrue(nextNone.Count == 0, "NextWord sconosciuta restituisce vuoto");

config.PredictionEnabled = false;
AssertTrue(engine.PredictNextWord("buon").Count == 0, "NextWord spenta se predizione disattivata");
config.PredictionEnabled = true;

// 15. Test Checkpoint B: Ancoraggio popup riscrittura sopra/sotto campo + fallback
var popAbove = CaretPositionResolver.ResolvePopupPosition(
    new RectPx(300, 500, 302, 520), default, new RectPx(100, 100, 1200, 900), monPrimary, 540, 350);
AssertTrue(popAbove.Y < 500 && popAbove.X == 300, $"Popup ancorato sopra caret: {popAbove}");

var popBelow = CaretPositionResolver.ResolvePopupPosition(
    new RectPx(300, 80, 302, 100), default, new RectPx(100, 100, 1200, 900), monPrimary, 540, 350);
AssertTrue(popBelow.Y >= 100, $"Popup ancorato sotto caret se sopra manca spazio: {popBelow}");

var popFallbackWin = CaretPositionResolver.ResolvePopupPosition(
    default, default, new RectPx(100, 100, 1100, 900), monPrimary, 540, 350);
AssertTrue(popFallbackWin.X == 330 && popFallbackWin.Y == 474, $"Popup fallback finestra: {popFallbackWin}");

// 16. Test Checkpoint C: Regole spazi conservative
AssertEqual("ciao, come", engine.Evaluate("ciao,come").CorrectedWord, "Spazio mancante dopo virgola");
AssertEqual("ciao! come", engine.Evaluate("ciao!come").CorrectedWord, "Spazio mancante dopo !");
AssertTrue(!engine.Evaluate("example.com").ShouldCorrect, "Dominio .com invariato");
AssertTrue(!engine.Evaluate("file.txt").ShouldCorrect, "File .txt invariato");
AssertTrue(!engine.Evaluate("1,5").ShouldCorrect, "Numero decimale 1,5 invariato");
AssertTrue(!engine.Evaluate("l'amico").ShouldCorrect, "Elisione l'amico invariata");
AssertTrue(!engine.Evaluate("dell'anno").ShouldCorrect, "Elisione dell'anno invariata");
AssertTrue(SpaceRulesEngine.IsItalianElisionPrefix("l'"), "Prefisso eliso l' riconosciuto");
AssertTrue(SpaceRulesEngine.IsItalianElisionPrefix("dell'"), "Prefisso eliso dell' riconosciuto");

config.FixSpaceAfterPunctuation = false;
AssertTrue(!engine.Evaluate("ciao,come").ShouldCorrect, "Toggle FixSpaceAfterPunctuation disattivabile");
config.FixSpaceAfterPunctuation = true;

config.FixSplitMergedWords = true;
AssertEqual("ciao come", engine.Evaluate("ciaocome").CorrectedWord, "Parola attaccata evidente ciaocome -> ciao come");
AssertTrue(!engine.Evaluate("buongiorno").ShouldCorrect, "Parola composta valida buongiorno non divisa");
config.FixSplitMergedWords = false;

// 17. Test Checkpoint D: Profili app
var profDiscord = ExclusionManager.ResolveProfile("Discord.exe", config);
AssertTrue(profDiscord is not null && profDiscord.Name == "Discord" && profDiscord.AutocorrectEnabled, "Profilo Discord risolto");
var profCode = ExclusionManager.ResolveProfile("Code", config);
AssertTrue(profCode is not null && profCode.Name == "Codice" && !profCode.AutocorrectEnabled, "Profilo Codice disabilita autocorrect");
var profBrowser = ExclusionManager.ResolveProfile("chrome", config);
AssertTrue(profBrowser is not null && profBrowser.Name == "Browser", "Profilo Browser risolto");

config.LanguageMode = LanguageMode.ItalianOnly;
AssertEqual("c'è", engine.Evaluate("c’e’").CorrectedWord, "Apostrofo tipografico nel refuso");
AssertEqual("teh", engine.Evaluate("teh").CorrectedWord, "Regola inglese fuori lingua");
AssertEqual("documentazioni", engine.Evaluate("documentazioni").CorrectedWord, "Forma flessa nella coda");
config.LanguageMode = LanguageMode.EnglishOnly;
AssertEqual("cant", engine.Evaluate("cant", "a").CorrectedWord, "Cant come sostantivo");
AssertEqual("can't", engine.Evaluate("cant", "I").CorrectedWord, "Contrazione inglese dopo soggetto");
AssertTrue(!engine.Evaluate("https://geogle.dev").ShouldCorrect, "URL escluso");
AssertTrue(!engine.Evaluate("@dont").ShouldCorrect, "Handle escluso");
AssertTrue(!engine.Evaluate("rollback").ShouldCorrect, "Gergo da preservare");
AssertTrue(engine.RecordCorrectionFeedback("dont", accepted: false), "Rifiuto appreso");
AssertTrue(!engine.Evaluate("dont").ShouldCorrect, "Rifiuto protegge la grafia");
config.CorrectionVotes.Remove("dont");
AssertEqual("don't", engine.Evaluate("dont").CorrectedWord, "Rimozione del peso reversibile");
AssertTrue(engine.RecordCorrectionFeedback("message", accepted: true), "Conferma appresa su parola nota");
AssertTrue(!engine.RecordCorrectionFeedback("due parole", accepted: false), "Nessuna frase persistente");
AssertTrue(!engine.RecordCorrectionFeedback("test@example.com", accepted: false), "Nessun identificatore appreso");
AssertTrue(!engine.RecordCorrectionFeedback("@handle", accepted: false), "Nessun handle appreso");
engine.ObserveCompletedWord("open", "document");
engine.ObserveCompletedWord("open", "document");
AssertTrue(engine.PredictNextWord("open").Contains("document"), "Coppia nota appresa in RAM");
AssertTrue(!config.CorrectionVotes.ContainsKey("open document"), "La coppia non entra nei pesi persistenti");
config.LearnFromCorrections = false;
AssertTrue(!engine.RecordCorrectionFeedback("message", accepted: true), "Apprendimento disattivabile");
AssertTrue(!engine.PredictNextWord("open").Contains("document"), "Il modello disattivato ignora le coppie apprese");
engine.ObserveCompletedWord("open", "source");
engine.ObserveCompletedWord("open", "source");
config.LearnFromCorrections = true;
AssertTrue(!engine.PredictNextWord("open").Contains("source"), "Nessuna coppia registrata durante la pausa");
engine.ClearSessionLearning();
AssertTrue(!engine.PredictNextWord("open").Contains("document"), "Il reset cancella le coppie della sessione");
Console.WriteLine($"Copertura unione lessici: IT={engine.ItalianCoverageCount}; EN={engine.EnglishCoverageCount}");
AssertTrue(engine.ItalianCoverageCount > 3000000, "Catalogo morfologico italiano caricato");
AssertTrue(engine.EnglishCoverageCount > 120000, "Catalogo morfologico inglese caricato");
config.LanguageMode = LanguageMode.ItalianOnly;
AssertEqual("valid_word", engine.Evaluate("riprogrammassimo").Reason, "Congiuntivo italiano fuori lista frequenze");
AssertEqual("valid_word", engine.Evaluate("rincorressimo").Reason, "Forma verbale italiana riconosciuta");
AssertEqual("valid_word", engine.Evaluate("accartocciandolo").Reason, "Gerundio con clitico riconosciuto");
AssertEqual("valid_word", engine.Evaluate("Ristrutturassero").Reason, "Forma italiana con iniziale maiuscola");
config.LanguageMode = LanguageMode.EnglishOnly;
AssertEqual("valid_word", engine.Evaluate("incompatibilities").Reason, "Plurale inglese fuori lista frequenze");
AssertEqual("valid_word", engine.Evaluate("uncharacteristically").Reason, "Avverbio inglese fuori lista frequenze");
AssertEqual("valid_word", engine.Evaluate("crosschecked").Reason, "Passato inglese fuori lista frequenze");
var additionalCases = new (LanguageMode Mode, string Previous, string Input, string Expected)[]
{
    (LanguageMode.FrenchOnly, "je", "bonjourr", "bonjour"),
    (LanguageMode.FrenchOnly, "une", "ecole", "école"),
    (LanguageMode.FrenchOnly, "en", "environnemment", "environnement"),
    (LanguageMode.FrenchOnly, "une", "réorganisation", "réorganisation"),
    (LanguageMode.FrenchOnly, "je", "l’homme", "l’homme"),
    (LanguageMode.FrenchOnly, "projet", "GitHub", "GitHub"),
    (LanguageMode.SpanishOnly, "un", "corazon", "corazón"),
    (LanguageMode.SpanishOnly, "hasta", "manana", "mañana"),
    (LanguageMode.SpanishOnly, "muy", "imporatnte", "importante"),
    (LanguageMode.SpanishOnly, "ayer", "desarrollábamos", "desarrollábamos"),
    (LanguageMode.SpanishOnly, "es", "camión", "camión"),
    (LanguageMode.SpanishOnly, "yo", "Docker", "Docker")
};

foreach (var (mode, previous, input, expected) in additionalCases)
{
    config.LanguageMode = mode;
    AssertEqual(expected, engine.Evaluate(input, previous).CorrectedWord, $"{mode}: {input}");
}
config.LanguageMode = LanguageMode.FrenchOnly;
AssertTrue(engine.GetAdditionalCoverage(config.LanguageMode) > 400000, "Catalogo francese caricato");
AssertTrue(engine.Predict("environn").Contains("environnement"), "Predizione francese");
AssertTrue(engine.PredictNextWord("bonne").Contains("journée"), "Contesto francese");
config.LanguageMode = LanguageMode.SpanishOnly;
AssertTrue(engine.GetAdditionalCoverage(config.LanguageMode) > 600000, "Catalogo spagnolo caricato");
AssertTrue(engine.Predict("impor").Contains("importante"), "Predizione spagnola");
AssertTrue(engine.PredictNextWord("buenos").Contains("días"), "Contesto spagnolo");

Console.WriteLine($"Risultato test: {passed} PASS, {failed} FAIL");
var corpus = new (LanguageMode Mode, string Previous, string Input, string Expected)[]
{
    (LanguageMode.ItalianOnly, "dimmi", "perche", "perché"),
    (LanguageMode.ItalianOnly, "una", "citta", "città"),
    (LanguageMode.ItalianOnly, "in", "realta", "realtà"),
    (LanguageMode.ItalianOnly, "", "c’e’", "c'è"),
    (LanguageMode.ItalianOnly, "", "com’e’", "com'è"),
    (LanguageMode.ItalianOnly, "sono", "daccordo", "d'accordo"),
    (LanguageMode.ItalianOnly, "puoi", "corregere", "correggere"),
    (LanguageMode.ItalianOnly, "come", "semrpe", "sempre"),
    (LanguageMode.ItalianOnly, "eseguilo", "subitto", "subito"),
    (LanguageMode.ItalianOnly, "il", "documetno", "documento"),
    (LanguageMode.ItalianOnly, "buona", "gironata", "giornata"),
    (LanguageMode.ItalianOnly, "", "ciaocome", "ciao come"),
    (LanguageMode.ItalianOnly, "una", "bellagiornata", "bella giornata"),
    (LanguageMode.ItalianOnly, "ti", "holetto", "ho letto"),
    (LanguageMode.ItalianOnly, "avremo", "unaltro", "un altro"),
    (LanguageMode.ItalianOnly, "", "allimprovviso", "all'improvviso"),
    (LanguageMode.ItalianOnly, "lo", "farò", "farò"),
    (LanguageMode.ItalianOnly, "che", "correggevano", "correggevano"),
    (LanguageMode.ItalianOnly, "le", "documentazioni", "documentazioni"),
    (LanguageMode.ItalianOnly, "un", "po’", "po’"),
    (LanguageMode.ItalianOnly, "un", "po'", "po'"),
    (LanguageMode.EnglishOnly, "check", "teh", "the"),
    (LanguageMode.EnglishOnly, "I", "dont", "don't"),
    (LanguageMode.EnglishOnly, "will", "recieve", "receive"),
    (LanguageMode.EnglishOnly, "the", "mesage", "message"),
    (LanguageMode.EnglishOnly, "working", "wiht", "with"),
    (LanguageMode.EnglishOnly, "almost", "completly", "completely"),
    (LanguageMode.EnglishOnly, "good", "morinng", "morning"),
    (LanguageMode.EnglishOnly, "I", "havent", "haven't"),
    (LanguageMode.EnglishOnly, "a", "watemaelon", "watermelon"),
    (LanguageMode.EnglishOnly, "use", "git", "git"),
    (LanguageMode.EnglishOnly, "keep", "idempotency", "idempotency"),
    (LanguageMode.EnglishOnly, "wait", "respawn", "respawn"),
    (LanguageMode.EnglishOnly, "a", "cant", "cant"),
    (LanguageMode.ItalianOnly, "con", "teh", "teh"),
    (LanguageMode.EnglishOnly, "with", "piu", "piu"),
    (LanguageMode.AutoItEn, "server", "riavvialo", "riavvialo"),
    (LanguageMode.AutoItEn, "fai", "deploy", "deploy"),
    (LanguageMode.AutoItEn, "gioca", "ranked", "ranked"),
    (LanguageMode.AutoItEn, "il", "kubernetes", "kubernetes"),
    (LanguageMode.AutoItEn, "il", "rollback", "rollback"),
    (LanguageMode.AutoItEn, "usa", "npm", "npm"),
    (LanguageMode.AutoItEn, "ti", "pingano", "pingano"),
    (LanguageMode.AutoItEn, "prova", "wallbang", "wallbang"),
    (LanguageMode.AutoItEn, "vai", "speedrun", "speedrun"),
    (LanguageMode.AutoItEn, "con", "DevStudio", "DevStudio"),
    (LanguageMode.AutoItEn, "con", "Arianna", "Arianna"),
    (LanguageMode.AutoItEn, "con", "Sofia", "Sofia"),
    (LanguageMode.AutoItEn, "scrivi", "@handle", "@handle"),
    (LanguageMode.AutoItEn, "apri", "https://geogle.dev", "https://geogle.dev"),
    (LanguageMode.AutoItEn, "invia", "test@geogle.com", "test@geogle.com"),
    (LanguageMode.AutoItEn, "usa", "get_user", "get_user"),
    (LanguageMode.AutoItEn, "usa", "fetchUser", "fetchUser"),
    (LanguageMode.AutoItEn, "usa", "qwen2.5:7b", "qwen2.5:7b"),
    (LanguageMode.AutoItEn, "è", "l’uomo", "l’uomo"),
    (LanguageMode.AutoItEn, "è", "buongiorno", "buongiorno"),
    (LanguageMode.AutoItEn, "il", "portafoglio", "portafoglio"),
    (LanguageMode.AutoItEn, "per", "qual'è", "qual è"),
    (LanguageMode.AutoItEn, "", "né", "né"),
    (LanguageMode.AutoItEn, "un", "l'altro", "l'altro")
};
config.FixSplitMergedWords = true;
var evaluateWithContext = typeof(AutocorrectEngine).GetMethod("Evaluate", [typeof(string), typeof(string)]);
int correct = 0, missed = 0, wrong = 0, falsePositive = 0, preserved = 0;
foreach (var (mode, previous, input, expected) in corpus)
{
    config.LanguageMode = mode;
    if (previous.Length > 0) engine.Evaluate(previous);
    var result = evaluateWithContext is null ? engine.Evaluate(input)
        : (CorrectionResult)evaluateWithContext.Invoke(engine, [input, previous])!;
    if (result.CorrectedWord == expected)
    {
        if (input == expected) preserved++; else correct++;
    }
    else
    {
        if (input == expected) falsePositive++;
        else if (!result.ShouldCorrect) missed++;
        else wrong++;
        Console.WriteLine($"CORPUS {input} => {result.CorrectedWord} (atteso {expected}; {result.Reason})");
    }
}
Console.WriteLine($"CORPUS corrette={correct}; mancate={missed}; errate={wrong}; falsi positivi={falsePositive}; preservate={preserved}");
config.LanguageMode = LanguageMode.AutoItEn;
var latencySamples = new double[corpus.Length * 100];
for (int i = 0; i < latencySamples.Length; i++)
{
    int caseIndex = i % corpus.Length;
    var start = Stopwatch.GetTimestamp();
    engine.Evaluate(corpus[caseIndex].Input);
    latencySamples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}
Array.Sort(latencySamples);
var currentProcess = Process.GetCurrentProcess();
currentProcess.Refresh();
Console.WriteLine(FormattableString.Invariant($"CORPUS p50={latencySamples[latencySamples.Length / 2]:F4}ms; p95={latencySamples[latencySamples.Length * 95 / 100]:F4}ms; media={latencySamples.Average():F4}ms; working set={currentProcess.WorkingSet64 / 1048576d:F1} MiB"));

return failed == 0 ? 0 : 1;
