using System.Diagnostics;
using LiveDeskEngine.Library;
using Microsoft.Data.Sqlite;

internal static class LibraryLookupBenchmark
{
    internal static void Run()
    {
        string directory = Directory.CreateTempSubdirectory("livedesk-lookup-").FullName;
        try
        {
            using var store = new Store(directory);
            // Seed one transaction so setup does not dominate benchmark runtime.
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "library.db") }.ToString()))
            {
                db.Open();
                using var seed = db.CreateCommand();
                seed.CommandText = """
                    WITH RECURSIVE seq(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM seq WHERE i<5000)
                    INSERT INTO wallpapers SELECT 'fixture-'||i,'Scene '||i,'Space','scene.html',0,0 FROM seq;
                    """;
                seed.ExecuteNonQuery();
            }
            const string id = "fixture-4999";
            Measure("List + FirstOrDefault", () => store.List().FirstOrDefault(w => w.Id == id));
            Measure("Find", () => store.Find(id));

            static void Measure(string name, Func<Wallpaper?> lookup)
            {
                for (int i = 0; i < 5; i++) _ = lookup();
                var elapsed = new double[101];
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < elapsed.Length; i++)
                {
                    long start = Stopwatch.GetTimestamp();
                    if (lookup()?.Id != id) throw new InvalidOperationException("Benchmark lookup failed");
                    elapsed[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                long bytes = (GC.GetAllocatedBytesForCurrentThread() - allocated) / elapsed.Length;
                Array.Sort(elapsed);
                Console.WriteLine(FormattableString.Invariant($"{name}: median {elapsed[50]:F3} ms, p95 {elapsed[95]:F3} ms, {bytes} allocated bytes/lookup"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }
}
