using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal sealed class WordbookInfo
    {
        public string id { get; set; }
        public string name { get; set; }
        public string category { get; set; }
        public string description { get; set; }
        public int count { get; set; }
        public long size { get; set; }
        public string sha256 { get; set; }
        public string file { get; set; }
    }

    internal sealed class WordbookCatalog
    {
        public int version { get; set; }
        public WordbookInfo[] books { get; set; }
    }

    internal sealed class PlanWord
    {
        public string Key { get; set; }
        public string Word { get; set; }
        public string Meaning { get; set; }
    }

    internal sealed class StudyPlan
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string[] BookIds { get; set; }
        public string[] BookNames { get; set; }
        public bool Shuffled { get; set; }
        public long CreatedAt { get; set; }
        public long LastStudiedAt { get; set; }
        public PlanWord[] Words { get; set; }
        public Dictionary<string, VocabEntry> Progress { get; set; }

        [ScriptIgnore]
        internal int TotalCount { get { return Words == null ? 0 : Words.Length; } }

        internal bool Includes(string key)
        {
            return Words != null && Words.Any(w=>w!=null && w.Key==key);
        }

        internal int LearnedCount()
        {
            return CountBookProgress(v => v.ReviewCount > 0 || v.Mastered);
        }

        internal int MasteredCount()
        {
            return CountBookProgress(v => v.Mastered);
        }

        int CountBookProgress(Func<VocabEntry, bool> matches)
        {
            if (Words == null || Progress == null) return 0;
            return Words.Where(word => word != null && !String.IsNullOrEmpty(word.Key))
                .Select(word => word.Key).Distinct(StringComparer.Ordinal)
                .Count(key => {
                    VocabEntry entry;
                    return Progress.TryGetValue(key, out entry) && entry != null && matches(entry);
                });
        }

        internal int DueCount(long now, Func<string, bool> isStarred)
        {
            if (Progress == null) return 0;
            int n = 0;
            foreach (var kv in Progress)
            {
                if (kv.Value != null && !isStarred(kv.Key) && kv.Value.IsDue(now)) n++;
            }
            return n;
        }

        internal int UnseenCount(Func<string, bool> isStarred)
        {
            if (Words == null) return 0;
            int n = 0;
            foreach (var w in Words)
            {
                if (w == null || isStarred(w.Key)) continue;
                VocabEntry p = null;
                if (Progress == null || !Progress.TryGetValue(w.Key, out p) || p == null || p.IsNew) n++;
            }
            return n;
        }

        internal VocabEntry EntryFor(PlanWord pw)
        {
            VocabEntry existing = null;
            if (Progress != null && Progress.TryGetValue(pw.Key, out existing) && existing != null)
                return existing.Clone();
            return new VocabEntry
            {
                Key = pw.Key,
                Word = pw.Word,
                Ipa = Pronunciation.Lookup(pw.Word) ?? "",
                Translation = pw.Meaning ?? "",
                AddedAt = CreatedAt,
                Stage = 0,
                EaseFactor = 2.5,
                IntervalDays = 0,
                DueAt = 0
            };
        }
    }

    internal sealed class StudyPlanSummary
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string[] BookIds { get; set; }
        public string[] BookNames { get; set; }
        public bool Shuffled { get; set; }
        public long CreatedAt { get; set; }
        public long LastStudiedAt { get; set; }
        public int TotalCount { get; set; }
        public int LearnedCount { get; set; }
        public int MasteredCount { get; set; }
    }

    internal sealed class StudySessionCard
    {
        internal VocabEntry Entry;
        internal bool IsStarred;
        internal string PlanId;
        internal string SourceLabel;
        internal bool Requeued;
        internal bool MissedFirst;
    }

    internal sealed class WordbookStore
    {
        internal static readonly WordbookStore Local = new WordbookStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pisces", "Vocabulary"), VocabStore.Local);

        readonly string booksDir;
        readonly string plansDir;
        readonly string catalogCachePath;
        readonly string activePlanPath;
        readonly VocabStore vocab;
        readonly object gate = new object();
        bool activeSelectionLoaded;
        string activePlanId;
        StudyPlan loadedActivePlan;
        internal event Action Changed;

        static readonly HttpClient Http = CreateHttp();
        static HttpClient CreateHttp()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Pisces/" + GitHubUpdate.Current);
            return c;
        }

        internal WordbookStore(string rootDir, VocabStore vocab)
        {
            booksDir = Path.Combine(rootDir, "Books");
            plansDir = Path.Combine(rootDir, "Plans");
            catalogCachePath = Path.Combine(booksDir, "catalog.json");
            activePlanPath = Path.Combine(rootDir, "active-plan.json");
            this.vocab = vocab;
        }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }; }

        internal static string CatalogUrl { get { return UpdateMirror.Root + "/wordbooks/catalog.json"; } }
        internal static string BookUrl(string file) { return UpdateMirror.Root + "/wordbooks/" + Uri.EscapeDataString(file); }

        void Notify()
        {
            var h = Changed;
            if (h != null) h();
        }

        internal string LocalBookPath(string bookId)
        {
            return Path.Combine(booksDir, SafeId(bookId) + ".tsv");
        }

        internal string PlanFolder(string planId)
        {
            return Path.Combine(plansDir, SafeId(planId));
        }

        internal string PlanFile(string planId)
        {
            return Path.Combine(PlanFolder(planId), "plan.json");
        }

        static string SafeId(string id)
        {
            if (String.IsNullOrWhiteSpace(id)) return "default";
            var sb = new StringBuilder(id.Length);
            foreach (char c in id)
                sb.Append((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' ? c : '_');
            return sb.ToString();
        }

        internal bool IsBookDownloaded(WordbookInfo info)
        {
            if (info == null || String.IsNullOrWhiteSpace(info.id)) return false;
            string path = LocalBookPath(info.id);
            if (!File.Exists(path)) return false;
            if (info.size > 0 && new FileInfo(path).Length != info.size) return false;
            return true;
        }

        internal async Task<WordbookCatalog> FetchCatalog(CancellationToken token)
        {
            try
            {
                using (var resp = await Http.GetAsync(CatalogUrl, token).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    string raw = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var cat = Json().Deserialize<WordbookCatalog>(raw);
                    if (cat != null && cat.books != null && cat.books.Length > 0)
                    {
                        lock (gate)
                        {
                            try
                            {
                                Directory.CreateDirectory(booksDir);
                                File.WriteAllText(catalogCachePath, raw, new UTF8Encoding(false));
                            }
                            catch { }
                        }
                        return cat;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // Fall back to cached catalog when offline
                var cached = LoadCachedCatalog();
                if (cached != null) return cached;
                throw;
            }
            var fallback = LoadCachedCatalog();
            if (fallback != null) return fallback;
            throw new InvalidDataException("词书目录为空。");
        }

        internal WordbookCatalog LoadCachedCatalog()
        {
            lock (gate)
            {
                try
                {
                    if (!File.Exists(catalogCachePath)) return null;
                    return Json().Deserialize<WordbookCatalog>(File.ReadAllText(catalogCachePath, Encoding.UTF8));
                }
                catch { return null; }
            }
        }

        internal async Task DownloadBook(WordbookInfo info, CancellationToken token)
        {
            if (info == null || String.IsNullOrWhiteSpace(info.file))
                throw new ArgumentException("无效的词书信息。");
            using (var resp = await Http.GetAsync(BookUrl(info.file), token).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (!String.IsNullOrWhiteSpace(info.sha256))
                {
                    using (var sha = SHA256.Create())
                    {
                        string got = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                        if (!String.Equals(got, info.sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("词书校验失败，请重试下载。");
                    }
                }
                lock (gate)
                {
                    Directory.CreateDirectory(booksDir);
                    string dest = LocalBookPath(info.id);
                    string tmp = dest + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(dest)) File.Replace(tmp, dest, null);
                    else File.Move(tmp, dest);
                }
            }
            Notify();
        }

        internal void DeleteDownloadedBook(string bookId)
        {
            lock (gate)
            {
                try
                {
                    string path = LocalBookPath(bookId);
                    if (File.Exists(path)) File.Delete(path);
                }
                catch { }
            }
            Notify();
        }

        internal PlanWord[] ReadLocalBook(string bookId)
        {
            string path = LocalBookPath(bookId);
            if (!File.Exists(path)) return new PlanWord[0];
            var list = new List<PlanWord>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int tab = line.IndexOf('\t');
                string word = (tab >= 0 ? line.Substring(0, tab) : line).Trim();
                string meaning = tab >= 0 ? line.Substring(tab + 1).Trim() : "";
                string key = VocabStore.NormalizeKey(word);
                if (key == null || !seen.Add(key)) continue;
                list.Add(new PlanWord { Key = key, Word = word, Meaning = meaning });
            }
            return list.ToArray();
        }

        /* ==================== Multi-Book Plan Creation & Archive ==================== */
        internal StudyPlan CreatePlan(WordbookInfo[] selectedBooks, bool forceShuffle)
        {
            if (selectedBooks == null || selectedBooks.Length == 0)
                throw new ArgumentException("请至少选择一本已下载的词书。");

            var merged = new List<PlanWord>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var book in selectedBooks)
            {
                foreach (var item in ReadLocalBook(book.id))
                {
                    if (seen.Add(item.Key)) merged.Add(item);
                }
            }
            if (merged.Count == 0)
                throw new InvalidOperationException("所选词书没有可用单词，请重新下载词书。");

            bool shuffle = selectedBooks.Length > 1 || forceShuffle;
            if (shuffle)
            {
                var rng = new Random();
                for (int i = merged.Count - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    var tmp = merged[i]; merged[i] = merged[j]; merged[j] = tmp;
                }
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string id = "plan-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string planName = selectedBooks.Length == 1
                ? selectedBooks[0].name
                : String.Join(" + ", selectedBooks.Take(2).Select(b => ShortBookName(b.name))) + (selectedBooks.Length > 2 ? " 等" + selectedBooks.Length + "本" : "");

            var plan = new StudyPlan
            {
                Id = id,
                Name = planName,
                BookIds = selectedBooks.Select(b => b.id).ToArray(),
                BookNames = selectedBooks.Select(b => b.name).ToArray(),
                Shuffled = shuffle,
                CreatedAt = now,
                LastStudiedAt = now,
                Words = merged.ToArray(),
                Progress = new Dictionary<string, VocabEntry>(StringComparer.Ordinal)
            };

            lock (gate)
            {
                WriteJson(PlanFile(plan.Id), plan);
                SetActivePlanLocked(plan);
            }
            Notify();
            return plan;
        }

        static string ShortBookName(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) return "";
            return name.Replace("大学英语", "").Replace("英语专业", "专").Replace("领域英语", "").Trim();
        }

        internal void SavePlan(StudyPlan plan)
        {
            if (plan == null || String.IsNullOrWhiteSpace(plan.Id)) return;
            lock (gate)
            {
                try { WriteJson(PlanFile(plan.Id), plan); }
                catch (Exception ex)
                {
                    loadedActivePlan = null;
                    throw new StudyStorageException(PlanFile(plan.Id),ex);
                }
            }
        }

        internal static void WriteJson(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, Json().Serialize(value), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal StudyPlan LoadPlan(string planId)
        {
            if (String.IsNullOrWhiteSpace(planId)) return null;
            lock (gate)
            {
                if (loadedActivePlan != null && loadedActivePlan.Id == planId) return loadedActivePlan;
                string file = PlanFile(planId);

                try
                {
                    var plan = Json().Deserialize<StudyPlan>(File.ReadAllText(file, Encoding.UTF8));
                    if (plan != null && plan.Id == planId && plan.Words != null)
                    {
                        if (plan.Progress == null) plan.Progress = new Dictionary<string, VocabEntry>(StringComparer.Ordinal);
                        // Earlier versions copied unrelated notebook reviews into every active plan.
                        var members = new HashSet<string>(plan.Words.Where(w=>w!=null).Select(w=>w.Key));
                        foreach(var key in plan.Progress.Keys.Where(k=>!members.Contains(k)).ToArray())
                            plan.Progress.Remove(key);
                        return plan;
                    }
                }
                catch (Exception ex) { throw new StudyStorageException(file,ex); }
                throw new StudyStorageException(file,new InvalidDataException());
            }
        }

        internal string ActivePlanId()
        {
            lock (gate)
            {
                if (activeSelectionLoaded) return activePlanId;
                string id;

                try
                {
                    id = ReadActiveSelection();
                    activePlanId = id;
                    activeSelectionLoaded = true;
                    return id;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                // Migration is only safe if the selection was never written.
                catch (Exception ex) { throw new StudyStorageException(activePlanPath,ex); }

                try
                {
                    if (!vocab.TryReadLegacyPlanId(out id))
                    {
                        var saved = ListSavedPlans();
                        if (saved.Length != 1) return null;
                        id = saved[0].Id;
                    }
                }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
                if (!String.IsNullOrWhiteSpace(id) && id != SafeId(id)) return null;
                id = String.IsNullOrWhiteSpace(id) ? null : id;
                try { SaveActiveSelectionLocked(id); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return id;
            }
        }

        string ReadActiveSelection()
        {
            string text = File.ReadAllText(activePlanPath, Encoding.UTF8).Trim();
            if (text == "null") return null; // Explicitly studying only the vocabulary notebook.
            string id = Json().DeserializeObject(text) as string;
            if (String.IsNullOrWhiteSpace(id) || id != SafeId(id)) throw new InvalidOperationException("词书计划记录无效。");
            return id;
        }

        void SaveActiveSelectionLocked(string id)
        {
            WriteJson(activePlanPath, id);
            activePlanId = id;
            activeSelectionLoaded = true;
        }

        void SetActivePlanLocked(StudyPlan plan)
        {
            string id = plan == null ? null : plan.Id;
            SaveActiveSelectionLocked(id);
            loadedActivePlan = plan;
            vocab.SetActivePlanId(id); // Keep the legacy field available for older builds.
        }

        internal StudyPlan ActivePlan()
        {
            lock (gate)
            {
                loadedActivePlan = LoadPlan(ActivePlanId());
                return loadedActivePlan;
            }
        }

        internal void ActivatePlan(string planId)
        {
            lock (gate)
            {
                var plan = LoadPlan(planId);
                if (plan == null && !String.IsNullOrWhiteSpace(planId))
                    throw new InvalidOperationException("无法读取所选词书计划。");
                SetActivePlanLocked(plan);
                if (plan != null)
                {
                    plan.LastStudiedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    SavePlan(plan);
                }
            }
            Notify();
        }

        // Permanent deletion only when user explicitly confirms. Old plan folders are NEVER deleted on switch!
        internal void DeletePlanPermanently(string planId)
        {
            if (String.IsNullOrWhiteSpace(planId)) return;
            lock (gate)
            {
                bool wasActive = ActivePlanId() == planId;
                string folder = PlanFolder(planId);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                if (wasActive)
                {
                    loadedActivePlan = null;
                    SetActivePlanLocked(null);
                }
            }
            Notify();
        }

        internal StudyPlanSummary[] ListSavedPlans()
        {
            var result = new List<StudyPlanSummary>();
            lock (gate)
            {
                if (!Directory.Exists(plansDir)) return result.ToArray();
                foreach (string dir in Directory.EnumerateDirectories(plansDir))
                {
                    string file = Path.Combine(dir, "plan.json");
                    if (!File.Exists(file)) continue;
                    try
                    {
                        var plan = Json().Deserialize<StudyPlan>(File.ReadAllText(file, Encoding.UTF8));
                        if (plan == null || String.IsNullOrWhiteSpace(plan.Id)) continue;
                        result.Add(new StudyPlanSummary
                        {
                            Id = plan.Id,
                            Name = plan.Name,
                            BookIds = plan.BookIds ?? new string[0],
                            BookNames = plan.BookNames ?? new string[0],
                            Shuffled = plan.Shuffled,
                            CreatedAt = plan.CreatedAt,
                            LastStudiedAt = plan.LastStudiedAt,
                            TotalCount = plan.TotalCount,
                            LearnedCount = plan.LearnedCount(),
                            MasteredCount = plan.MasteredCount()
                        });
                    }
                    catch { }
                }
            }
            return result.OrderByDescending(p => p.LastStudiedAt).ThenByDescending(p => p.CreatedAt).ToArray();
        }

        internal VocabEntry RecordPlanReview(string planId, VocabEntry cardEntry, int rating)
        {
            var plan = LoadPlan(planId);
            if (plan == null || cardEntry == null || !plan.Includes(cardEntry.Key)) return null;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            VocabEntry updated;
            lock (gate)
            {
                VocabEntry existing;
                if (!plan.Progress.TryGetValue(cardEntry.Key, out existing) || existing == null)
                    existing = plan.EntryFor(plan.Words.First(w=>w!=null && w.Key==cardEntry.Key));
                StudyScheduler.ApplyReview(existing, rating, now);
                plan.Progress[cardEntry.Key] = existing;
                plan.LastStudiedAt = now;
                updated = existing.Clone();
                SavePlan(plan);
            }
            Notify();
            return updated;
        }

        internal void RestorePlanSnapshot(string planId,string key,VocabEntry previous,long timestamp)
        {
            lock(gate)
            {
                var plan=LoadPlan(planId);
                if(plan==null || !plan.Includes(key))return;
                if(previous==null)plan.Progress.Remove(key);
                else plan.Progress[key]=previous.Clone();
                plan.LastStudiedAt=timestamp;
                SavePlan(plan);
            }
            Notify();
        }

        internal void EnrichPlanEntry(string planId, string key, string ipa, VocabSense[] senses, string exampleEn, string exampleZh)
        {
            var plan = LoadPlan(planId);
            if (plan == null || String.IsNullOrWhiteSpace(key)) return;
            bool changed = false;
            lock (gate)
            {
                VocabEntry item;
                if (!plan.Progress.TryGetValue(key, out item) || item == null)
                {
                    var pw = plan.Words.FirstOrDefault(w => w != null && w.Key == key);
                    if (pw == null) return;
                    item = plan.EntryFor(pw);
                    plan.Progress[key] = item;
                }
                if (!String.IsNullOrWhiteSpace(ipa) && String.IsNullOrWhiteSpace(item.Ipa)) { item.Ipa = ipa; changed = true; }
                if (senses != null && senses.Length > 0 && (item.Senses == null || item.Senses.Length == 0)) { item.Senses = senses; changed = true; }
                if (!String.IsNullOrWhiteSpace(exampleEn)) { item.ExampleEn = exampleEn; item.ExampleZh = exampleZh ?? ""; changed = true; }
            }
            if (changed) SavePlan(plan);
        }

        /* ==================== Priority Queue Builder (Starred ALWAYS First!) ==================== */
        internal StudySessionCard[] BuildPrioritySession(VocabStore vocab, bool includeAllFallback, int maxCount, long now)
        {
            var queue = new List<StudySessionCard>();
            var addedKeys = new HashSet<string>(StringComparer.Ordinal);
            var starredAll = vocab.All();
            var plan = ActivePlan();
            var membership = plan==null ? null : new HashSet<string>(plan.Words.Where(w=>w!=null).Select(w=>w.Key));
            string planLabel = plan == null ? "" : "词书 · " + plan.Name;

            // Priority 1: Starred due reviews (highest forgetting risk first)
            foreach (var w in starredAll.Where(w => w.IsDue(now)).OrderBy(w => w.RetentionPercent(now)).ThenBy(w => w.DueAt))
            {
                if (queue.Count >= maxCount) break;
                if (addedKeys.Add(w.Key))
                    queue.Add(new StudySessionCard { Entry = w.Clone(), IsStarred = true, PlanId = plan != null && membership.Contains(w.Key) ? plan.Id : null, SourceLabel = "★ 收藏优先 · 待复习" });
            }

            // Priority 2: Starred newly collected words (newest first)
            foreach (var w in starredAll.Where(w => w.IsNew).OrderByDescending(w => w.AddedAt))
            {
                if (queue.Count >= maxCount) break;
                if (addedKeys.Add(w.Key))
                    queue.Add(new StudySessionCard { Entry = w.Clone(), IsStarred = true, PlanId = plan != null && membership.Contains(w.Key) ? plan.Id : null, SourceLabel = "★ 收藏优先 · 新收藏" });
            }

            // Priority 3: Active plan due reviews
            if (plan != null && queue.Count < maxCount && plan.Progress != null)
            {
                var planDue = plan.Progress.Values
                    .Where(w => w != null && !addedKeys.Contains(w.Key) && w.IsDue(now))
                    .OrderBy(w => w.RetentionPercent(now))
                    .ThenBy(w => w.DueAt);
                foreach (var w in planDue)
                {
                    if (queue.Count >= maxCount) break;
                    if (addedKeys.Add(w.Key))
                        queue.Add(new StudySessionCard { Entry = w.Clone(), IsStarred = false, PlanId = plan.Id, SourceLabel = planLabel + " · 待复习" });
                }
            }

            // Priority 4: Active plan unseen words (in persisted / shuffled order)
            if (plan != null && queue.Count < maxCount && plan.Words != null)
            {
                foreach (var pw in plan.Words)
                {
                    if (queue.Count >= maxCount) break;
                    if (pw == null || addedKeys.Contains(pw.Key)) continue;
                    VocabEntry p = null;
                    if (plan.Progress != null && plan.Progress.TryGetValue(pw.Key, out p) && p != null && !p.IsNew) continue;
                    if (addedKeys.Add(pw.Key))
                        queue.Add(new StudySessionCard { Entry = plan.EntryFor(pw), IsStarred = false, PlanId = plan.Id, SourceLabel = planLabel });
                }
            }

            // Fallback (自由温习): mastered/upcoming starred words first, then active plan words
            if (queue.Count == 0 && includeAllFallback)
            {
                foreach (var w in starredAll.OrderBy(w => w.Mastered ? 1 : 0).ThenBy(w => w.RetentionPercent(now)))
                {
                    if (queue.Count >= maxCount) break;
                    if (addedKeys.Add(w.Key))
                        queue.Add(new StudySessionCard { Entry = w.Clone(), IsStarred = true, PlanId = plan != null && membership.Contains(w.Key) ? plan.Id : null, SourceLabel = "★ 收藏温习" });
                }
                if (plan != null && queue.Count < maxCount && plan.Words != null)
                {
                    foreach (var pw in plan.Words)
                    {
                        if (queue.Count >= maxCount) break;
                        if (pw == null || addedKeys.Contains(pw.Key)) continue;
                        if (addedKeys.Add(pw.Key))
                            queue.Add(new StudySessionCard { Entry = plan.EntryFor(pw), IsStarred = false, PlanId = plan.Id, SourceLabel = planLabel });
                    }
                }
            }

            return queue.ToArray();
        }
    }
}
