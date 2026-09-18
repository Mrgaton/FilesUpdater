using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FilesUpdaterLib;
using FilesUpdaterLib.Helper;
using FilesCompiler;

namespace FilesTests
{
    internal class Program
    {
        static async Task<int> Main(string[] args)
        {
            AnsiHelper.InitConsle();

            Console.WriteLine("=== Running PathFilterEngine Tests ===");

            int testsPassed = 0;
            int testsFailed = 0;

            void Assert(bool condition, string testName)
            {
                if (condition)
                {
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[PASS] {testName}");
                    Console.ResetColor();
                    testsPassed++;
                }
                else
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"[FAIL] {testName}");
                    Console.ResetColor();
                    testsFailed++;
                }
            }

            // Test 1: Direct PathFilterEngine tests
            Console.WriteLine("\n--- Test Suite 1: PathFilterEngine Trie Evaluation ---");
            var engine = new PathFilterEngine();
            engine.GlobalExcludedExtensions.Add(".pdb");
            engine.AddRule("credentials.json", isIncluded: false, isFile: true);
            engine.AddRule("cache", isIncluded: false, isFile: false);

            // Hierarchy:
            // exclude "packages"
            // include "packages/v2.0-Production"
            // exclude "packages/v2.0-Production/userdata"
            // exclude "packages/v2.0-Production/logs"
            engine.AddRule("packages", isIncluded: false, isFile: false);
            engine.AddRule("packages/v2.0-Production", isIncluded: true, isFile: false);
            engine.AddRule("packages/v2.0-Production/userdata", isIncluded: false, isFile: false);
            engine.AddRule("packages/v2.0-Production/logs", isIncluded: false, isFile: false);

            // Directory recursion checks
            Assert(engine.ShouldRecurseDirectory("packages") == true, "Should recurse 'packages' because it has included descendant v2.0-Production");
            Assert(engine.ShouldRecurseDirectory("packages/v1.0-Legacy") == false, "Should NOT recurse 'packages/v1.0-Legacy' (excluded branch)");
            Assert(engine.ShouldRecurseDirectory("packages/v2.0-Production") == true, "Should recurse 'packages/v2.0-Production' (explicitly included)");
            Assert(engine.ShouldRecurseDirectory("packages/v2.0-Production/modules") == true, "Should recurse 'packages/v2.0-Production/modules' (inherits include)");
            Assert(engine.ShouldRecurseDirectory("packages/v2.0-Production/userdata") == false, "Should NOT recurse 'packages/v2.0-Production/userdata' (explicitly excluded)");
            Assert(engine.ShouldRecurseDirectory("packages/v2.0-Production/logs") == false, "Should NOT recurse 'packages/v2.0-Production/logs' (explicitly excluded)");
            Assert(engine.ShouldRecurseDirectory("cache") == false, "Should NOT recurse 'cache' (global excluded dir)");

            // File inclusion checks
            Assert(engine.ShouldIncludeFile("assets/logo.png") == true, "Root assets should be included by default");
            Assert(engine.ShouldIncludeFile("packages/v1.0-Legacy/app.dll") == false, "Unrelated package files should be excluded");
            Assert(engine.ShouldIncludeFile("packages/v2.0-Production/main.exe") == true, "v2.0-Production main executable should be included");
            Assert(engine.ShouldIncludeFile("packages/v2.0-Production/modules/core.dll") == true, "v2.0-Production modules should be included");
            Assert(engine.ShouldIncludeFile("packages/v2.0-Production/userdata/profile1/data.bin") == false, "v2.0-Production userdata should be excluded");
            Assert(engine.ShouldIncludeFile("packages/v2.0-Production/logs/app.log") == false, "v2.0-Production logs should be excluded");
            Assert(engine.ShouldIncludeFile("packages/v2.0-Production/modules/core.pdb") == false, ".pdb extension in included folder should still be excluded");
            Assert(engine.ShouldIncludeFile("credentials.json") == false, "credentials.json global exclusion should be excluded");

            // Directory protection checks
            Assert(engine.IsDirectoryProtected("packages") == true, "packages is protected from deletion");
            Assert(engine.IsDirectoryProtected("packages/v2.0-Production/userdata") == true, "userdata is protected from deletion");
            Assert(engine.IsDirectoryProtected("normal_empty_folder") == false, "normal_empty_folder is NOT protected from deletion");

            // Test 2: JSON Configuration Loading with includeDirectories / includeFiles / excludedDirectories / excludedFiles
            Console.WriteLine("\n--- Test Suite 2: includeDirectories / includeFiles / excludedDirectories / excludedFiles ---");
            string testJson = """
            {
                "endpoint": "https://example.com/cdn",
                "proyectName": "EnterpriseApp",
                "installPath": "C:\\Program Files\\EnterpriseApp",
                "includeDirectories": [
                    "packages/v2.0-Production"
                ],
                "includeFiles": [
                    "configs/runtime.json"
                ],
                "excludedDirectories": [
                    "cache",
                    "packages",
                    "packages/v2.0-Production/userdata",
                    "packages/v2.0-Production/temp"
                ],
                "excludedFiles": [
                    "credentials.json"
                ],
                "excludedExtensions": [
                    ".pdb",
                    ".log"
                ]
            }
            """;

            await UserConfigLoader.LoadFrom(testJson);
            Assert(UserConfigLoader.Loaded == true, "UserConfigLoader loaded successfully");
            Assert(PathFilterEngine.Current.ShouldRecurseDirectory("packages") == true, "Loader: recurse 'packages'");
            Assert(PathFilterEngine.Current.ShouldRecurseDirectory("packages/v1.0-Legacy") == false, "Loader: prune 'packages/v1.0-Legacy'");
            Assert(PathFilterEngine.Current.ShouldRecurseDirectory("packages/v2.0-Production/userdata") == false, "Loader: prune 'userdata'");
            Assert(PathFilterEngine.Current.ShouldIncludeFile("packages/v2.0-Production/main.exe") == true, "Loader: include v2.0-Production/main.exe");
            Assert(PathFilterEngine.Current.ShouldIncludeFile("configs/runtime.json") == true, "Loader: include configs/runtime.json");
            Assert(PathFilterEngine.Current.ShouldIncludeFile("packages/v2.0-Production/userdata/profile1/data.bin") == false, "Loader: exclude userdata");
            Assert(PathFilterEngine.Current.ShouldIncludeFile("credentials.json") == false, "Loader: exclude root credentials.json");
            Assert(PathFilterEngine.Current.ShouldIncludeFile("packages/v2.0-Production/credentials.json") == false, "Loader: exclude credentials.json inside included package");
            Assert(PathFilterEngine.Current.ShouldRecurseDirectory("packages/v2.0-Production/cache") == false, "Loader: prune global 'cache' folder inside included package");
            Assert(PathFilterEngine.Current.ShouldIncludeFile("packages/v2.0-Production/cache/temp.bin") == false, "Loader: exclude files inside global 'cache' folder");
            Assert(PathFilterEngine.Current.ShouldIncludeFile("packages/v2.0-Production/modules/core.pdb") == false, "Loader: exclude .pdb");

            // Test 3: Real FileSystem Integration Test with Temp Directory
            Console.WriteLine("\n--- Test Suite 3: Filesystem Scanning & Cleanup Simulation ---");
            string tempDir = Path.Combine(Path.GetTempPath(), "FilesUpdaterTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                // Create mock file structure
                Directory.CreateDirectory(Path.Combine(tempDir, "assets"));
                File.WriteAllText(Path.Combine(tempDir, "assets", "logo.png"), "logo data");

                Directory.CreateDirectory(Path.Combine(tempDir, "packages", "v1.0-Legacy"));
                File.WriteAllText(Path.Combine(tempDir, "packages", "v1.0-Legacy", "app.dll"), "old binary");

                Directory.CreateDirectory(Path.Combine(tempDir, "packages", "v2.0-Production", "modules"));
                File.WriteAllText(Path.Combine(tempDir, "packages", "v2.0-Production", "modules", "core.dll"), "core module");
                File.WriteAllText(Path.Combine(tempDir, "packages", "v2.0-Production", "modules", "core.pdb"), "debug symbols");

                Directory.CreateDirectory(Path.Combine(tempDir, "packages", "v2.0-Production", "userdata", "profile1"));
                File.WriteAllText(Path.Combine(tempDir, "packages", "v2.0-Production", "userdata", "profile1", "data.bin"), "user settings data");

                // Scan directory with Utils.GetDirFiles
                var scannedFiles = new System.Collections.Generic.HashSet<string>(Utils.GetDirFiles(tempDir), StringComparer.OrdinalIgnoreCase);

                Assert(scannedFiles.Contains(Path.Combine("assets", "logo.png")), "Utils.GetDirFiles found assets/logo.png");
                Assert(scannedFiles.Contains(Path.Combine("packages", "v2.0-Production", "modules", "core.dll")), "Utils.GetDirFiles found v2.0-Production core.dll");
                Assert(!scannedFiles.Contains(Path.Combine("packages", "v1.0-Legacy", "app.dll")), "Utils.GetDirFiles did NOT scan legacy package (excluded & pruned)");
                Assert(!scannedFiles.Contains(Path.Combine("packages", "v2.0-Production", "userdata", "profile1", "data.bin")), "Utils.GetDirFiles did NOT scan userdata (excluded & pruned)");
                Assert(!scannedFiles.Contains(Path.Combine("packages", "v2.0-Production", "modules", "core.pdb")), "Utils.GetDirFiles did NOT scan .pdb file");

                // Test RemoveUnmatchingFiles (Simulate client side cleanup)
                // Server snapshot only has assets/logo.png and v2.0-Production core.dll
                var validRemoteFiles = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    Path.Combine("assets", "logo.png"),
                    Path.Combine("packages", "v2.0-Production", "modules", "core.dll")
                };

                // Add an orphan file in an INCLUDED zone (should be removed)
                string orphanFile = Path.Combine(tempDir, "packages", "v2.0-Production", "modules", "old_obsolete_module.dll");
                File.WriteAllText(orphanFile, "obsolete file deleted on server");

                int removed = Utils.RemoveUnmatchingFiles(tempDir, validRemoteFiles);

                Assert(removed == 1, "RemoveUnmatchingFiles removed exactly 1 orphan file in included zone");
                Assert(!File.Exists(orphanFile), "Orphan file old_obsolete_module.dll was deleted");
                Assert(File.Exists(Path.Combine(tempDir, "packages", "v1.0-Legacy", "app.dll")), "User package v1.0-Legacy was PROTECTED and NOT deleted");
                Assert(File.Exists(Path.Combine(tempDir, "packages", "v2.0-Production", "userdata", "profile1", "data.bin")), "User data was PROTECTED and NOT deleted");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }

            // Test 4: CdcDedupAnalyzer Two-Path Update Reusability Tests
            Console.WriteLine("\n--- Test Suite 4: CdcDedupAnalyzer Two-Path Update & CDC Reusability ---");
            string baseDir = Path.Combine(Path.GetTempPath(), "CdcTest_Base_" + Guid.NewGuid().ToString("N"));
            string updateDir = Path.Combine(Path.GetTempPath(), "CdcTest_Update_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(baseDir);
            Directory.CreateDirectory(updateDir);

            try
            {
                // Helper to create repeating pattern buffers
                byte[] pattern1 = new byte[256 * 1024];
                new Random(42).NextBytes(pattern1);

                byte[] pattern2 = new byte[256 * 1024];
                new Random(84).NextBytes(pattern2);

                byte[] largeBufferV1 = new byte[512 * 1024];
                new Random(1234).NextBytes(largeBufferV1);

                byte[] largeBufferV2 = (byte[])largeBufferV1.Clone();
                // Modify a small 16-byte portion in the middle of largeBufferV2
                for (int i = 250 * 1024; i < 250 * 1024 + 16; i++)
                {
                    largeBufferV2[i] = (byte)(largeBufferV2[i] ^ 0xFF);
                }

                // 1. Unchanged file
                File.WriteAllBytes(Path.Combine(baseDir, "unchanged.dat"), pattern1);
                File.WriteAllBytes(Path.Combine(updateDir, "unchanged.dat"), pattern1);

                // 2. Renamed file (same content, different path)
                File.WriteAllBytes(Path.Combine(baseDir, "original_name.dat"), pattern2);
                File.WriteAllBytes(Path.Combine(updateDir, "renamed_name.dat"), pattern2);

                // 3. Deleted file
                File.WriteAllBytes(Path.Combine(baseDir, "obsolete_file.dat"), new byte[64 * 1024]);

                // 4. Added file
                byte[] addedData = new byte[128 * 1024];
                new Random(999).NextBytes(addedData);
                File.WriteAllBytes(Path.Combine(updateDir, "brand_new_file.dat"), addedData);

                // 5. Modified file (large file with CDC boundary preservation)
                File.WriteAllBytes(Path.Combine(baseDir, "game_assets.bin"), largeBufferV1);
                File.WriteAllBytes(Path.Combine(updateDir, "game_assets.bin"), largeBufferV2);

                var settings = new CdcDedupAnalyzer.Settings
                {
                    MinChunkSize = 16 * 1024,
                    AverageChunkSize = 64 * 1024,
                    MaxChunkSize = 128 * 1024,
                    Normalization = 2
                };

                var analyzer = new CdcDedupAnalyzer(settings);
                var updateReport = await analyzer.AnalyzeAsync(baseDir, updateDir);

                Console.WriteLine("\nGenerated Update Report Output:\n" + updateReport.ToString());

                Assert(updateReport.BaseFilesCount == 4, "Base files count == 4");
                Assert(updateReport.UpdateFilesCount == 4, "Update files count == 4");
                Assert(updateReport.UnchangedFilesCount == 1, "Unchanged files count == 1 (unchanged.dat)");
                Assert(updateReport.RenamedFilesCount == 1, "Renamed files count == 1 (renamed_name.dat)");
                Assert(updateReport.DeletedFilesCount == 1, "Deleted files count == 1 (obsolete_file.dat)");
                Assert(updateReport.AddedFilesCount == 1, "Added files count == 1 (brand_new_file.dat)");
                Assert(updateReport.ModifiedFilesCount == 1, "Modified files count == 1 (game_assets.bin)");

                Assert(updateReport.ReusedChunksCount > 0, "CDC reused chunks count > 0");
                Assert(updateReport.ReusedBytes > 0, "CDC reused bytes > 0");
                Assert(updateReport.ReusabilityPercent > 50.0, $"CDC reusability percent is high (>50%): was {updateReport.ReusabilityPercent:F2}%");
                Assert(updateReport.DownloadPayloadReductionPercent > 50.0, $"Download payload reduction is high (>50%): was {updateReport.DownloadPayloadReductionPercent:F2}%");
                Assert(updateReport.TopModifiedFiles.Count == 1, "Top modified files contains game_assets.bin");
                Assert(updateReport.TopModifiedFiles[0].RelativePath == "game_assets.bin", "Top modified file name is game_assets.bin");
                Assert(updateReport.TopModifiedFiles[0].ReusedBytes > 0, "Modified file reused chunks/bytes from V1");

                // Single folder analysis check
                var singleReport = await analyzer.AnalyzeAsync(baseDir);
                Assert(singleReport.FilesScanned == 4, "Single folder analysis scanned 4 files");
                Assert(singleReport.TotalBytes > 0, "Single folder total bytes > 0");
            }
            finally
            {
                try { Directory.Delete(baseDir, true); } catch { }
                try { Directory.Delete(updateDir, true); } catch { }
            }

            Console.WriteLine($"\n=== Results: {testsPassed} Passed, {testsFailed} Failed ===");
            return testsFailed == 0 ? 0 : 1;
        }
    }
}