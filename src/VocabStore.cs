using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal sealed class StudyStorageException : IOException
    {
        internal StudyStorageException(string file, Exception reason)
            : base("无法读写学习数据 " + Path.GetFileName(file) + "，请检查文件占用或磁盘空间后重试。", reason) { }
    }

    internal sealed class VocabSense
    {
        public string Pos { get; set; }
        public string Meaning { get; set; }
    }

    internal sealed class VocabEntry
    {
        public string Key { get; set; }
        public string Word { get; set; }
        public string Ipa { get; set; }
        public string Translation { get; set; }
        public VocabSense[] Senses { get; set; }
        public string Context { get; set; }
        public string ExampleEn { get; set; }
        public string ExampleZh { get; set; }
        public long AddedAt { get; set; }

        // Ebbinghaus + SM-2 spaced repetition state
        public int Stage { get; set; }
        public double EaseFactor { get; set; }
        public double IntervalDays { get; set; }
        public long DueAt { get; set; }
        public long LastReviewedAt { get; set; }
        public int ReviewCount { get; set; }
        public int LapseCount { get; set; }
        public bool Mastered { get; set; }

        [ScriptIgnore]
        internal bool IsNew { get { return ReviewCount == 0 && !Mastered; } }

        internal bool IsDue(long now)
        {
            return !Mastered && !IsNew && DueAt <= now;
        }

        internal int RetentionPercent(long now)
        {
            if (Mastered) return 100;
            if (IsNew || LastReviewedAt <= 0) return 0;
            double elapsedDays = Math.Max(0, (now - LastReviewedAt) / 86400.0);
            double stability = Math.Max(0.45, Math.Max(0.5, IntervalDays) * 1.4427);
            double r = Math.Exp(-elapsedDays / stability);
            return Math.Max(5, Math.Min(100, (int)Math.Round(r * 100)));
        }

        internal string StageLabel()
        {
            if (Mastered) return "已掌握";
            if (IsNew) return "新词";
            if (Stage <= 1) return "初记";
            if (Stage <= 3) return "巩固中";
            if (Stage <= 5) return "较熟悉";
            return "长期记忆";
        }

        internal string DueLabel(long now)
        {
            if (Mastered) return "已掌握";
            if (IsNew) return "待首学";
            long delta = DueAt - now;
            if (delta <= 0) return "待复习";
            if (delta < 3600) return Math.Max(1, (int)Math.Ceiling(delta / 60.0)) + " 分钟后";
            if (delta < 86400) return Math.Max(1, (int)Math.Round(delta / 3600.0)) + " 小时后";
            return Math.Max(1, (int)Math.Round(delta / 86400.0)) + " 天后";
        }

        internal string PrimaryMeaning()
        {
            if (!String.IsNullOrWhiteSpace(Translation)) return Translation.Trim();
            if (Senses != null && Senses.Length > 0)
            {
                var first = Senses.FirstOrDefault(s => s != null && !String.IsNullOrWhiteSpace(s.Meaning));
                if (first != null) return (String.IsNullOrWhiteSpace(first.Pos) ? "" : first.Pos + " ") + first.Meaning.Trim();
            }
            return "";
        }

        internal string DisplayIpa()
        {
            if (String.IsNullOrWhiteSpace(Ipa)) return "";
            return Pronunciation.EnglishDisplay(Ipa);
        }

        internal VocabEntry Clone()
        {
            return new VocabEntry
            {
                Key = Key,
                Word = Word,
                Ipa = Ipa,
                Translation = Translation,
                Senses = Senses == null ? null : Senses.Select(s => s == null ? null : new VocabSense { Pos = s.Pos, Meaning = s.Meaning }).ToArray(),
                Context = Context,
                ExampleEn = ExampleEn,
                ExampleZh = ExampleZh,
                AddedAt = AddedAt,
                Stage = Stage,
                EaseFactor = EaseFactor <= 0 ? 2.5 : EaseFactor,
                IntervalDays = IntervalDays,
                DueAt = DueAt,
                LastReviewedAt = LastReviewedAt,
                ReviewCount = ReviewCount,
                LapseCount = LapseCount,
                Mastered = Mastered
            };
        }
    }

    internal sealed class StudyStats
    {
        public int DailyGoal { get; set; }
        public int StreakDays { get; set; }
        public string LastStudyDate { get; set; }
        public int TotalReviews { get; set; }
        public bool? AutoSpeak { get; set; }
        public bool? AutoAiEnrich { get; set; }
        public string ActivePlanId { get; set; }
        public Dictionary<string, int> DailyCounts { get; set; }

        public StudyStats()
        {
            DailyGoal = 20;
            AutoSpeak = true;
            AutoAiEnrich = true;
            DailyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        internal bool AutoSpeakEnabled { get { return !AutoSpeak.HasValue || AutoSpeak.Value; } }
        internal bool AutoAiEnrichEnabled { get { return !AutoAiEnrich.HasValue || AutoAiEnrich.Value; } }

        internal int TodayCount(DateTime localNow)
        {
            string key = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            int count;
            return DailyCounts != null && DailyCounts.TryGetValue(key, out count) ? count : 0;
        }

        internal int EffectiveStreak(DateTime localNow)
        {
            if (StreakDays <= 0 || String.IsNullOrEmpty(LastStudyDate)) return 0;
            string today = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string yesterday = localNow.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return LastStudyDate == today || LastStudyDate == yesterday ? StreakDays : 0;
        }

        internal void RecordReview(DateTime localNow)
        {
            if (DailyCounts == null) DailyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (DailyGoal <= 0) DailyGoal = 20;
            string today = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string yesterday = localNow.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (LastStudyDate != today)
            {
                StreakDays = LastStudyDate == yesterday ? StreakDays + 1 : 1;
                LastStudyDate = today;
            }
            int cur;
            DailyCounts.TryGetValue(today, out cur);
            DailyCounts[today] = cur + 1;
            TotalReviews++;
            // Keep last 45 days of daily counts
            string cutoff = localNow.AddDays(-45).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var old in DailyCounts.Keys.Where(k => String.CompareOrdinal(k, cutoff) < 0).ToArray())
                DailyCounts.Remove(old);
        }
    }

    // Ebbinghaus forgetting-curve milestones combined with SM-2 ease adaptation.
    internal static class StudyScheduler
    {
        // Classic Ebbinghaus review milestones in days: 1d, 2d, 4d, 7d, 15d, 30d
        internal static readonly double[] EbbinghausDays = { 1, 2, 4, 7, 15, 30 };

        // Rating: 1 = Again (不认识), 2 = Hard (模糊), 3 = Good (认识), 4 = Easy/Master (太简单)
        internal static double NextIntervalDays(VocabEntry entry, int rating)
        {
            double ef = entry.EaseFactor > 0 ? entry.EaseFactor : 2.5;
            if (rating <= 1) return 0.5; // Re-queued in current session, then due in 12h
            if (rating == 4) return 60;  // Mark mastered
            if (rating == 2)
            {
                if (entry.IsNew || entry.Stage <= 0) return 0.5;
                return Math.Max(1, Math.Round(Math.Max(1, entry.IntervalDays) * 1.2, 1));
            }
            // rating == 3 (Good): follow Ebbinghaus ladder first, then SM-2 exponential growth
            int nextStage = entry.Stage + 1;
            if (nextStage <= EbbinghausDays.Length)
                return EbbinghausDays[nextStage - 1];
            return Math.Min(180, Math.Round(Math.Max(30, entry.IntervalDays) * ef));
        }

        internal static string PreviewInterval(VocabEntry entry, int rating)
        {
            if (rating <= 1) return "本轮重现";
            if (rating == 4) return "标为掌握";
            double days = NextIntervalDays(entry, rating);
            if (days < 1) return Math.Max(1, (int)Math.Round(days * 24)) + " 小时后";
            return ((int)Math.Round(days)) + " 天后";
        }

        internal static void ApplyReview(VocabEntry entry, int rating, long now)
        {
            double ef = entry.EaseFactor > 0 ? entry.EaseFactor : 2.5;
            entry.ReviewCount++;
            entry.LastReviewedAt = now;
            if (rating <= 1)
            {
                entry.Stage = 0;
                entry.LapseCount++;
                entry.EaseFactor = Math.Max(1.3, ef - 0.20);
                entry.IntervalDays = 0.5;
                entry.Mastered = false;
                entry.DueAt = now + (long)(0.5 * 86400);
            }
            else if (rating == 2)
            {
                entry.Stage = Math.Max(1, entry.Stage);
                entry.EaseFactor = Math.Max(1.3, ef - 0.12);
                entry.IntervalDays = NextIntervalDays(entry, 2);
                entry.Mastered = false;
                entry.DueAt = now + (long)Math.Round(entry.IntervalDays * 86400);
            }
            else if (rating == 3)
            {
                entry.IntervalDays = NextIntervalDays(entry, 3);
                entry.Stage = Math.Min(7, entry.Stage + 1);
                entry.EaseFactor = Math.Min(2.8, ef + 0.05);
                entry.Mastered = entry.Stage >= 7;
                entry.DueAt = now + (long)Math.Round(entry.IntervalDays * 86400);
            }
            else
            {
                entry.Stage = 7;
                entry.EaseFactor = Math.Min(2.8, ef + 0.12);
                entry.IntervalDays = 60;
                entry.Mastered = true;
                entry.DueAt = now + 60L * 86400;
            }
        }

        internal static VocabEntry[] BuildSession(VocabEntry[] all, bool includeAllFallback, int maxCount, long now)
        {
            var due = all.Where(w => w.IsDue(now))
                .OrderBy(w => w.RetentionPercent(now))
                .ThenBy(w => w.DueAt)
                .ToList();
            var fresh = all.Where(w => w.IsNew)
                .OrderByDescending(w => w.AddedAt)
                .ToList();
            var queue = new List<VocabEntry>();
            queue.AddRange(due);
            queue.AddRange(fresh);
            if (queue.Count == 0 && includeAllFallback)
            {
                queue.AddRange(all.OrderBy(w => w.Mastered ? 1 : 0)
                    .ThenBy(w => w.RetentionPercent(now))
                    .ThenBy(w => w.LastReviewedAt));
            }
            return queue.Take(maxCount).Select(w => w.Clone()).ToArray();
        }
    }

    internal sealed partial class VocabStore
    {
        internal static readonly VocabStore Local = new VocabStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pisces", "Vocabulary"));

        readonly string directory;
        readonly string wordsPath;
        readonly string statsPath;
        readonly object gate = new object();
        Dictionary<string, VocabEntry> cache;
        StudyStats statsCache;
        internal event Action Changed;

        internal VocabStore(string directory)
        {
            this.directory = directory;
            wordsPath = Path.Combine(directory, "words.json");
            statsPath = Path.Combine(directory, "stats.json");
        }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }; }

        internal static string NormalizeKey(string word)
        {
            if (String.IsNullOrWhiteSpace(word)) return null;
            return Regex.Replace(word.Trim(), @"\s+", " ").ToLowerInvariant();
        }

        void EnsureLoaded()
        {
            if (cache != null) return;
            var words = new Dictionary<string,VocabEntry>(StringComparer.Ordinal);
            var items = ReadData(wordsPath, new VocabEntry[0]);
            foreach (var item in items)
            {
                string key = item == null ? null : NormalizeKey(item.Key ?? item.Word);
                if (key == null) throw new StudyStorageException(wordsPath,new InvalidDataException());
                item.Key = key;
                if (String.IsNullOrWhiteSpace(item.Word)) item.Word = key;
                if (item.EaseFactor <= 0) item.EaseFactor = 2.5;
                words[key] = item;
            }
            statsCache = ReadData(statsPath,new StudyStats());
            if (statsCache.DailyGoal <= 0) statsCache.DailyGoal = 20;
            if (statsCache.DailyCounts == null) statsCache.DailyCounts = new Dictionary<string,int>();
            cache = words;
        }

        static T ReadData<T>(string path,T initial) where T:class
        {
            try
            {
                var data = Json().Deserialize<T>(File.ReadAllText(path,Encoding.UTF8));
                if (data == null) throw new InvalidDataException();
                return data;
            }
            catch (FileNotFoundException) { return initial; }
            catch (DirectoryNotFoundException) { return initial; }
            catch (Exception ex) { throw new StudyStorageException(path,ex); }
        }

        void Persist(string file,object data)
        {
            try { WordbookStore.WriteJson(file,data); }
            catch (Exception ex)
            {
                // Never report an in-memory mutation as committed. Reload on the next operation.
                cache = null;
                statsCache = null;
                throw new StudyStorageException(file,ex);
            }
        }

        void SaveWordsLocked()
        {
            Persist(wordsPath,cache.Values.OrderByDescending(v=>v.AddedAt).ToArray());
        }

        void SaveStatsLocked() { Persist(statsPath,statsCache); }

        void Notify()
        {
            var h = Changed;
            if (h != null) h();
        }

        internal bool Contains(string word)
        {
            string key = NormalizeKey(word);
            if (key == null) return false;
            lock (gate)
            {
                EnsureLoaded();
                return cache.ContainsKey(key);
            }
        }

        internal VocabEntry[] All()
        {
            lock (gate)
            {
                EnsureLoaded();
                return cache.Values.OrderByDescending(v => v.AddedAt).Select(v => v.Clone()).ToArray();
            }
        }

        internal StudyStats GetStats()
        {
            lock (gate)
            {
                EnsureLoaded();
                return new StudyStats
                {
                    DailyGoal = statsCache.DailyGoal,
                    StreakDays = statsCache.StreakDays,
                    LastStudyDate = statsCache.LastStudyDate,
                    TotalReviews = statsCache.TotalReviews,
                    AutoSpeak = statsCache.AutoSpeakEnabled,
                    AutoAiEnrich = statsCache.AutoAiEnrichEnabled,
                    ActivePlanId = statsCache.ActivePlanId,
                    DailyCounts = new Dictionary<string, int>(statsCache.DailyCounts, StringComparer.Ordinal)
                };
            }
        }

        internal bool TryReadLegacyPlanId(out string planId)
        {
            planId = null;
            lock (gate)
            {
                try
                {
                    var data = Json().DeserializeObject(File.ReadAllText(statsPath, Encoding.UTF8)) as Dictionary<string, object>;
                    object value;
                    if (data == null || !data.TryGetValue("ActivePlanId", out value)) return false;
                    planId = value as string;
                    return value == null || planId != null;
                }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
                catch (ArgumentException) { return false; }
                catch (InvalidOperationException) { return false; }
            }
        }

        internal void SetDailyGoal(int goal)
        {
            goal = Math.Max(5, Math.Min(200, goal));
            lock (gate)
            {
                EnsureLoaded();
                statsCache.DailyGoal = goal;
                SaveStatsLocked();
            }
            Notify();
        }

        internal void SetAutoSpeak(bool enabled)
        {
            lock (gate)
            {
                EnsureLoaded();
                statsCache.AutoSpeak = enabled;
                SaveStatsLocked();
            }
        }

        internal void SetAutoAiEnrich(bool enabled)
        {
            lock (gate)
            {
                EnsureLoaded();
                statsCache.AutoAiEnrich = enabled;
                SaveStatsLocked();
            }
        }

        internal void SetActivePlanId(string planId)
        {
            lock (gate)
            {
                EnsureLoaded();
                statsCache.ActivePlanId = String.IsNullOrWhiteSpace(planId) ? null : planId.Trim();
                SaveStatsLocked();
            }
            Notify();
        }

        internal void RecordDailyActivity()
        {
            lock (gate)
            {
                EnsureLoaded();
                statsCache.RecordReview(DateTime.Now);
                SaveStatsLocked();
            }
            Notify();
        }

        // Only restore activity counters. Settings may have changed since grading.
        internal void RestoreActivity(StudyStats before)
        {
            lock(gate)
            {
                EnsureLoaded();
                statsCache.TotalReviews=before.TotalReviews;
                statsCache.LastStudyDate=before.LastStudyDate;
                statsCache.StreakDays=before.StreakDays;
                statsCache.DailyCounts=new Dictionary<string,int>(before.DailyCounts);
                SaveStatsLocked();
            }
            Notify();
        }

        internal VocabEntry Snapshot(string key)
        {
            lock(gate)
            {
                EnsureLoaded();
                VocabEntry entry;
                return cache.TryGetValue(NormalizeKey(key),out entry) ? entry.Clone() : null;
            }
        }

        internal bool ToggleFromEntry(VocabEntry entry)
        {
            if (entry == null || String.IsNullOrWhiteSpace(entry.Word)) return false;
            string key = NormalizeKey(entry.Key ?? entry.Word);
            if (key == null) return false;
            bool added;
            lock (gate)
            {
                EnsureLoaded();
                if (cache.ContainsKey(key))
                {
                    cache.Remove(key);
                    SaveWordsLocked();
                    added = false;
                }
                else
                {
                    var clone = entry.Clone();
                    clone.Key = key;
                    clone.AddedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if (clone.EaseFactor <= 0) clone.EaseFactor = 2.5;
                    cache[key] = clone;
                    SaveWordsLocked();
                    added = true;
                }
            }
            Notify();
            return added;
        }

        internal int[] ForecastDays(int days, StudyPlan activePlan = null)
        {
            var counts = new int[days];
            var todayStart = DateTime.Now.Date;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            lock (gate)
            {
                EnsureLoaded();
                foreach (var w in cache.Values)
                {
                    seen.Add(w.Key);
                    if (w.Mastered) continue;
                    if (w.IsNew || w.DueAt <= now) { counts[0]++; continue; }
                    var dueLocal = DateTimeOffset.FromUnixTimeSeconds(w.DueAt).LocalDateTime.Date;
                    int diff = (int)(dueLocal - todayStart).TotalDays;
                    if (diff <= 0) counts[0]++;
                    else if (diff < days) counts[diff]++;
                }
            }
            if (activePlan != null && activePlan.Progress != null)
            {
                foreach (var kv in activePlan.Progress)
                {
                    var w = kv.Value;
                    if (w == null || w.Mastered || seen.Contains(kv.Key)) continue;
                    if (w.IsNew) continue;
                    if (w.DueAt <= now) { counts[0]++; continue; }
                    var dueLocal = DateTimeOffset.FromUnixTimeSeconds(w.DueAt).LocalDateTime.Date;
                    int diff = (int)(dueLocal - todayStart).TotalDays;
                    if (diff <= 0) counts[0]++;
                    else if (diff < days) counts[diff]++;
                }
            }
            return counts;
        }

        internal void RestoreSnapshot(VocabEntry previous)
        {
            if (previous == null) return;
            string key = NormalizeKey(previous.Key ?? previous.Word);
            if (key == null) return;
            lock (gate)
            {
                EnsureLoaded();
                cache[key] = previous.Clone();
                SaveWordsLocked();
            }
            Notify();
        }

        internal void UpdateEntry(string wordKey, string translation, string ipa, string context, string exampleEn, string exampleZh)
        {
            string key = NormalizeKey(wordKey);
            if (key == null) return;
            bool changed = false;
            lock (gate)
            {
                EnsureLoaded();
                VocabEntry item;
                if (cache.TryGetValue(key, out item))
                {
                    if (!String.IsNullOrWhiteSpace(translation)) item.Translation = translation.Trim();
                    item.Ipa = (ipa ?? "").Trim();
                    item.Context = (context ?? "").Trim();
                    item.ExampleEn = (exampleEn ?? "").Trim();
                    item.ExampleZh = (exampleZh ?? "").Trim();
                    SaveWordsLocked();
                    changed = true;
                }
            }
            if (changed) Notify();
        }

        const string CsvHeader="Word,IPA,Translation,Context,ExampleEn,ExampleZh,Stage,ReviewCount,Mastered";
        static VocabEntry ParseExport(string line,long now,bool full)
        {
            // Pisces writes one record per line, escaping embedded quotes by doubling them.
            var fields=new List<string>();
            var field=new StringBuilder();
            bool quoted=false;
            for(int i=0;i<line.Length;i++)
            {
                char c=line[i];
                if(c=='"')
                {
                    if(quoted && i+1<line.Length && line[i+1]=='"'){field.Append(c);i++;}
                    else quoted=!quoted;
                }
                else if(c==',' && !quoted){fields.Add(field.ToString());field.Clear();}
                else field.Append(c);
            }
            fields.Add(field.ToString());
            int reviews;
            if(quoted || fields.Count!=(full?10:9) || !Int32.TryParse(fields[7],out reviews) ||
                reviews<0 || NormalizeKey(fields[0])==null)return null;
            if(full)
            {
                VocabEntry entry;
                try { entry=Json().Deserialize<VocabEntry>(fields[9]); }
                catch(ArgumentException){return null;}
                catch(InvalidOperationException){return null;}
                catch(FormatException){return null;}
                catch(OverflowException){return null;}
                if(entry==null || NormalizeKey(entry.Word)!=NormalizeKey(fields[0]) || entry.Stage<0 ||
                    entry.Stage>7 || entry.ReviewCount<0 || entry.DueAt<0 || entry.DueAt>253402300799L)return null;
                entry.Key=NormalizeKey(entry.Word);
                return entry;
            }
            bool mastered=fields[8]=="Yes";
            return new VocabEntry {Word=fields[0],Key=NormalizeKey(fields[0]),Ipa=fields[1],Translation=fields[2],
                Context=fields[3],ExampleEn=fields[4],ExampleZh=fields[5],ReviewCount=reviews,Mastered=mastered,
                AddedAt=now,DueAt=now,EaseFactor=2.5,Stage=mastered?7:fields[6]=="长期记忆"?6:
                    fields[6]=="较熟悉"?4:fields[6]=="巩固中"?2:reviews>0?1:0};
        }

        internal Tuple<int, int, int> ImportLines(string rawText)
        {
            int added = 0, updated = 0, skipped = 0;
            if (String.IsNullOrWhiteSpace(rawText)) return Tuple.Create(0, 0, 0);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            lock (gate)
            {
                EnsureLoaded();
                string header=lines[0].Trim().TrimStart('\ufeff');
                bool full=header==CsvHeader+",PiscesEntry";
                bool exported=full || header==CsvHeader;
                foreach (var raw in lines.Skip(exported?1:0))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    if(exported)
                    {
                        var item=ParseExport(line,now,full);
                        if(item==null || cache.ContainsKey(item.Key)){skipped++;continue;}
                        cache.Add(item.Key,item);
                        added++;
                        continue;
                    }
                    string wordPart, meaningPart = null;
                    int tab = line.IndexOf('\t');
                    if (tab > 0)
                    {
                        wordPart = line.Substring(0, tab).Trim();
                        meaningPart = line.Substring(tab + 1).Trim();
                    }
                    else
                    {
                        var m = Regex.Match(line, @"^([A-Za-z][A-Za-z'\- ]{0,48}?)(?:\s{2,}|\s*[,，:：]\s*|\s+(?=[^\x00-\x7F]))(.+)$");
                        if (m.Success) { wordPart = m.Groups[1].Value.Trim(); meaningPart = m.Groups[2].Value.Trim(); }
                        else wordPart = line;
                    }
                    if (!Regex.IsMatch(wordPart, @"^[A-Za-z][A-Za-z'\- ]{0,48}$")) { skipped++; continue; }
                    string key = NormalizeKey(wordPart);
                    if (key == null) { skipped++; continue; }
                    if (String.IsNullOrWhiteSpace(meaningPart))
                    {
                        var gloss = Morphology.English.Entry(key);
                        if (gloss != null && !String.IsNullOrWhiteSpace(gloss.Gloss)) meaningPart = gloss.Gloss;
                    }
                    VocabEntry existing;
                    if (cache.TryGetValue(key, out existing))
                    {
                        if (!String.IsNullOrWhiteSpace(meaningPart) && String.IsNullOrWhiteSpace(existing.Translation))
                        {
                            existing.Translation = meaningPart;
                            updated++;
                        }
                        else skipped++;
                    }
                    else
                    {
                        cache[key] = new VocabEntry
                        {
                            Key = key,
                            Word = wordPart,
                            Ipa = Pronunciation.Lookup(wordPart) ?? "",
                            Translation = meaningPart ?? "待补充释义",
                            AddedAt = now - added,
                            Stage = 0,
                            EaseFactor = 2.5,
                            IntervalDays = 0,
                            DueAt = now
                        };
                        added++;
                    }
                }
                if (added > 0 || updated > 0) SaveWordsLocked();
            }
            if (added > 0 || updated > 0) Notify();
            return Tuple.Create(added, updated, skipped);
        }

        internal string ExportCsv()
        {
            var sb = new StringBuilder();
            sb.AppendLine(CsvHeader+",PiscesEntry");
            foreach (var w in All())
            {
                sb.Append(Csv(w.Word)).Append(',')
                  .Append(Csv(w.DisplayIpa())).Append(',')
                  .Append(Csv(w.PrimaryMeaning())).Append(',')
                  .Append(Csv(w.Context)).Append(',')
                  .Append(Csv(w.ExampleEn)).Append(',')
                  .Append(Csv(w.ExampleZh)).Append(',')
                  .Append(Csv(w.StageLabel())).Append(',')
                  .Append(w.ReviewCount).Append(',')
                  .Append(w.Mastered ? "Yes" : "No").Append(',')
                  .Append(Csv(Json().Serialize(w))).AppendLine();
            }
            return sb.ToString();
        }

        static string Csv(string v)
        {
            string s = (v ?? "").Replace("\r", " ").Replace("\n", " ");
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        static readonly string[] FallbackDistractors = {
            "暂时的；转瞬即逝的", "显著的；引人注目的", "脆弱的；易碎的", "普遍的；常见的",
            "模棱两可的；含糊的", "连贯的；条理清晰的", "谨慎的；小心翼翼的", "不可避免的；必然的",
            "复杂的；错综复杂的", "勤勉的；孜孜不倦的", "激进的；根本的", "微妙的；不易察觉的",
            "充沛的；丰富的", "严厉的；严格的", "自发的；自然产生的", "有韧性的；能迅速恢复的"
        };

        internal string[] DistractorMeanings(string excludeKey, string excludeMeaning, int count, IEnumerable<PlanWord> extraPool = null)
        {
            var rng = new Random(Environment.TickCount ^ (excludeKey ?? "").GetHashCode());
            var pool = new List<string>();
            if (extraPool != null)
            {
                foreach (var pw in extraPool)
                {
                    if (pw == null || pw.Key == excludeKey || String.IsNullOrWhiteSpace(pw.Meaning)) continue;
                    string m = pw.Meaning.Trim();
                    if (m != "待补充释义" && !String.Equals(m, excludeMeaning, StringComparison.OrdinalIgnoreCase) && !pool.Contains(m))
                        pool.Add(m);
                    if (pool.Count >= 180) break;
                }
            }
            lock (gate)
            {
                EnsureLoaded();
                foreach (var w in cache.Values)
                {
                    if (w.Key == excludeKey) continue;
                    string m = w.PrimaryMeaning();
                    if (!String.IsNullOrWhiteSpace(m) && m != "待补充释义" && !String.Equals(m, excludeMeaning, StringComparison.OrdinalIgnoreCase) && !pool.Contains(m))
                        pool.Add(m);
                }
            }
            var chosen = pool.OrderBy(_ => rng.Next()).Take(count).ToList();
            if (chosen.Count < count)
            {
                foreach (var f in FallbackDistractors.OrderBy(_ => rng.Next()))
                {
                    if (chosen.Count >= count) break;
                    if (!String.Equals(f, excludeMeaning, StringComparison.OrdinalIgnoreCase) && !chosen.Contains(f))
                        chosen.Add(f);
                }
            }
            return chosen.ToArray();
        }

        internal int DueAndNewCount()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            lock (gate)
            {
                EnsureLoaded();
                return cache.Values.Count(w => w.IsNew || w.IsDue(now));
            }
        }

        internal bool ToggleFromReading(Reading reading)
        {
            string word = reading == null ? null : reading.VocabularyText;
            string key = NormalizeKey(word);
            if (key == null) return false;

            bool added;
            lock (gate)
            {
                EnsureLoaded();
                if (cache.ContainsKey(key))
                {
                    cache.Remove(key);
                    SaveWordsLocked();
                    added = false;
                }
                else
                {
                    var entry = BuildFromReading(word, key, reading);
                    cache[key] = entry;
                    SaveWordsLocked();
                    added = true;
                }
            }
            Notify();
            return added;
        }

        static VocabEntry BuildFromReading(string word, string key, Reading reading)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string ipa = reading.Entry != null && !String.IsNullOrWhiteSpace(reading.Entry.ipa)
                ? reading.Entry.ipa
                : reading.Result.ipa;
            if (String.IsNullOrWhiteSpace(ipa)) ipa = Pronunciation.Lookup(word);

            string translation = reading.Result.direction == reading.FirstLanguage + "-" + reading.SecondLanguage
                ? (reading.Selection ?? "").Trim()
                : (reading.Result.Plain ?? "").Trim();

            VocabSense[] senses = null;
            if (reading.Entry != null && reading.Entry.senses != null && reading.Entry.senses.Length > 0)
            {
                senses = reading.Entry.senses
                    .Where(s => s != null && !String.IsNullOrWhiteSpace(s.meaning))
                    .Select(s => new VocabSense { Pos = s.pos ?? "", Meaning = s.meaning.Trim() })
                    .ToArray();
            }

            string ctx = "";
            if (reading.Result.direction == reading.SecondLanguage + "-" + reading.FirstLanguage &&
                (!String.IsNullOrWhiteSpace(reading.Before) || !String.IsNullOrWhiteSpace(reading.After)))
            {
                ctx = Regex.Replace(((reading.Before ?? "") + (reading.Selection ?? "") + (reading.After ?? "")).Trim(), @"\s+", " ");
            }

            string exEn = null, exZh = null;
            if (reading.SenseExamples != null)
            {
                foreach (var pair in reading.SenseExamples.Values)
                {
                    if (pair != null && pair.Items != null && pair.Items.Length > 0)
                    {
                        exEn = pair.Items[0].Sentence;
                        exZh = pair.Items[0].Translation;
                        break;
                    }
                }
            }

            return new VocabEntry
            {
                Key = key,
                Word = word,
                Ipa = ipa ?? "",
                Translation = translation,
                Senses = senses,
                Context = ctx,
                ExampleEn = exEn,
                ExampleZh = exZh,
                AddedAt = now,
                Stage = 0,
                EaseFactor = 2.5,
                IntervalDays = 0,
                DueAt = now,
                LastReviewedAt = 0,
                ReviewCount = 0,
                LapseCount = 0,
                Mastered = false
            };
        }

        internal void EnrichFromDictionary(string word, DictionaryEntry dict)
        {
            string key = NormalizeKey(word);
            if (key == null || dict == null) return;
            bool changed = false;
            lock (gate)
            {
                EnsureLoaded();
                VocabEntry item;
                if (!cache.TryGetValue(key, out item)) return;
                if (String.IsNullOrWhiteSpace(item.Ipa) && !String.IsNullOrWhiteSpace(dict.ipa))
                {
                    item.Ipa = dict.ipa;
                    changed = true;
                }
                if ((item.Senses == null || item.Senses.Length == 0) && dict.senses != null && dict.senses.Length > 0)
                {
                    item.Senses = dict.senses
                        .Where(s => s != null && !String.IsNullOrWhiteSpace(s.meaning))
                        .Select(s => new VocabSense { Pos = s.pos ?? "", Meaning = s.meaning.Trim() })
                        .ToArray();
                    changed = true;
                }
                if (changed) SaveWordsLocked();
            }
            if (changed) Notify();
        }

        internal void EnrichExample(string word, string sentence, string translation)
        {
            string key = NormalizeKey(word);
            if (key == null || String.IsNullOrWhiteSpace(sentence)) return;
            bool changed = false;
            lock (gate)
            {
                EnsureLoaded();
                VocabEntry item;
                if (!cache.TryGetValue(key, out item)) return;
                if (item.ExampleEn != sentence || item.ExampleZh != translation)
                {
                    item.ExampleEn = sentence.Trim();
                    item.ExampleZh = (translation ?? "").Trim();
                    SaveWordsLocked();
                    changed = true;
                }
            }
            if (changed) Notify();
        }

        internal VocabEntry AddManual(string word, string meaning, string ipa = null, string context = null)
        {
            string key = NormalizeKey(word);
            if (key == null || String.IsNullOrWhiteSpace(meaning)) return null;
            string cleanWord = Regex.Replace(word.Trim(), @"\s+", " ");
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            VocabEntry result;
            lock (gate)
            {
                EnsureLoaded();
                VocabEntry existing;
                if (cache.TryGetValue(key, out existing))
                {
                    existing.Translation = meaning.Trim();
                    if (!String.IsNullOrWhiteSpace(ipa)) existing.Ipa = ipa.Trim();
                    if (!String.IsNullOrWhiteSpace(context)) existing.Context = context.Trim();
                    SaveWordsLocked();
                    result = existing.Clone();
                }
                else
                {
                    string resolvedIpa = !String.IsNullOrWhiteSpace(ipa) ? ipa.Trim() : (Pronunciation.Lookup(cleanWord) ?? "");
                    var item = new VocabEntry
                    {
                        Key = key,
                        Word = cleanWord,
                        Ipa = resolvedIpa,
                        Translation = meaning.Trim(),
                        Context = (context ?? "").Trim(),
                        AddedAt = now,
                        Stage = 0,
                        EaseFactor = 2.5,
                        IntervalDays = 0,
                        DueAt = now
                    };
                    cache[key] = item;
                    SaveWordsLocked();
                    result = item.Clone();
                }
            }
            Notify();
            return result;
        }

        internal void Remove(string word)
        {
            string key = NormalizeKey(word);
            if (key == null) return;
            bool removed;
            lock (gate)
            {
                EnsureLoaded();
                removed = cache.Remove(key);
                if (removed) SaveWordsLocked();
            }
            if (removed) Notify();
        }

        internal void SetMastered(string word, bool mastered)
        {
            string key = NormalizeKey(word);
            if (key == null) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool changed = false;
            lock (gate)
            {
                EnsureLoaded();
                VocabEntry item;
                if (cache.TryGetValue(key, out item))
                {
                    item.Mastered = mastered;
                    if (mastered)
                    {
                        item.Stage = 7;
                        item.IntervalDays = 60;
                        item.DueAt = now + 60L * 86400;
                        item.LastReviewedAt = now;
                    }
                    else
                    {
                        item.Stage = 0;
                        item.IntervalDays = 0;
                        item.DueAt = now;
                        item.ReviewCount = 0;
                    }
                    SaveWordsLocked();
                    changed = true;
                }
            }
            if (changed) Notify();
        }

        internal VocabEntry RecordReview(string word, int rating)
        {
            string key = NormalizeKey(word);
            if (key == null) return null;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            VocabEntry updated = null;
            lock (gate)
            {
                EnsureLoaded();
                VocabEntry item;
                if (!cache.TryGetValue(key, out item)) return null;
                StudyScheduler.ApplyReview(item, rating, now);
                statsCache.RecordReview(DateTime.Now);
                SaveWordsLocked();
                try { SaveStatsLocked(); }
                catch (StudyStorageException)
                {
                    try { File.Replace(wordsPath+".bak",wordsPath,null); }
                    catch(Exception ex) { throw new StudyStorageException(wordsPath,ex); }
                    throw;
                }
                updated = item.Clone();
            }
            Notify();
            return updated;
        }
    }
}
