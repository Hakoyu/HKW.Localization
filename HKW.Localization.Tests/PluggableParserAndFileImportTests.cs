using System.Collections;
using System.Text;
using HKW.Localization.Parsing;
using HKW.Localization.Providers;

namespace HKW.Localization.Tests;

[TestClass]
public sealed class PluggableParserAndFileImportTests
{
    private sealed class KeyValueLangParser : ILanguagePackParser
    {
        private static readonly string[] Extensions = [".kvlang", "kv"];

        public IReadOnlyList<string> FileExtensions => Extensions;

        public LanguagePack Parse(
            string content,
            string fallbackCultureCode,
            bool isExternal,
            Action<string>? metadataWarningReporter = null
        )
        {
            var root = new Dictionary<string, object?>(StringComparer.Ordinal);
            Dictionary<string, object?>? meta = null;

            using var reader = new StringReader(content);
            string? rawLine;
            while ((rawLine = reader.ReadLine()) is not null)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                    continue;

                var eqIndex = line.IndexOf('=');
                if (eqIndex <= 0)
                    throw new InvalidDataException($"Invalid key-value line '{line}'.");

                var keyPath = line.Substring(0, eqIndex).Trim();
                var value = line.Substring(eqIndex + 1).Trim();

                if (keyPath.StartsWith("$meta.", StringComparison.Ordinal))
                {
                    if (meta is null)
                    {
                        meta = new Dictionary<string, object?>(StringComparer.Ordinal);
                        root["$meta"] = meta;
                    }
                    var metaKey = keyPath.Substring("$meta.".Length);
                    if (string.Equals(metaKey, "isRtl", StringComparison.Ordinal))
                    {
                        meta[metaKey] = bool.TryParse(value, out var b) ? b : value;
                    }
                    else
                    {
                        meta[metaKey] = value;
                    }
                    continue;
                }

                InsertNested(root, keyPath.Split('.'), value);
            }

            return LanguagePackFlattener.FromNestedObject(
                root,
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        }

        private static void InsertNested(
            Dictionary<string, object?> current,
            string[] segments,
            string leafValue
        )
        {
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var segment = segments[i];
                if (current.TryGetValue(segment, out var next) is false)
                {
                    var child = new Dictionary<string, object?>(StringComparer.Ordinal);
                    current[segment] = child;
                    current = child;
                }
                else if (next is Dictionary<string, object?> childDict)
                {
                    current = childDict;
                }
                else
                {
                    throw new InvalidDataException(
                        $"Key collision at segment '{segment}' while building nested dictionary."
                    );
                }
            }

            var last = segments[segments.Length - 1];
            if (current.ContainsKey(last))
                throw new InvalidDataException($"Duplicate key '{last}'.");
            current[last] = leafValue;
        }
    }

    [TestMethod]
    public void LanguagePackFlattener_TypedAndNonGenericNestedDictionaries_MetadataWarningsAndErrors_ShouldWork()
    {
        var warnings = new List<string>();
        var nonGenericChild = new Hashtable
        {
            ["Save"] = "Salvar",
            ["Nested"] = new Dictionary<string, string> { ["Ok"] = "Tudo bem" },
        };

        var root = new Dictionary<string, object?>
        {
            ["$meta"] = new Hashtable
            {
                ["code"] = " pt-BR ",
                ["nativeName"] = "Português",
                ["englishName"] = "Portuguese",
                ["isRtl"] = "not-a-bool",
                ["parent"] = "pt",
            },
            ["Common"] = nonGenericChild,
        };

        var pack = LanguagePackFlattener.FromNestedObject(
            root,
            fallbackCultureCode: "fallback",
            isExternal: true,
            metadataWarningReporter: warnings.Add
        );

        Assert.AreEqual("pt-BR", pack.Metadata.CultureCode);
        Assert.AreEqual("Português", pack.Metadata.NativeName);
        Assert.AreEqual("Portuguese", pack.Metadata.EnglishName);
        Assert.AreEqual("pt", pack.Metadata.ParentCulture);
        Assert.IsFalse(pack.Metadata.IsRightToLeft);
        Assert.IsTrue(pack.Metadata.IsExternal);
        Assert.AreEqual("Salvar", pack.Entries["Common.Save"]);
        Assert.AreEqual("Tudo bem", pack.Entries["Common.Nested.Ok"]);
        Assert.HasCount(1, warnings);
        StringAssert.Contains(warnings[0], "$meta.isRtl");

        // 非字符串叶子应抛出 InvalidDataException
        Assert.ThrowsExactly<InvalidDataException>(() =>
            LanguagePackFlattener.FromNestedObject(
                new Dictionary<string, object?> { ["BadLeaf"] = 42 },
                "en",
                isExternal: false
            )
        );

        // 展平键冲突 (如 "A.B" 与嵌套 "A" -> "B") 应抛出 InvalidDataException
        Assert.ThrowsExactly<InvalidDataException>(() =>
            LanguagePackFlattener.FromNestedObject(
                new Dictionary<string, object?>
                {
                    ["A.B"] = "flat",
                    ["A"] = new Dictionary<string, object?> { ["B"] = "nested" },
                },
                "en",
                isExternal: false
            )
        );
    }

    [TestMethod]
    public void CustomParser_WithEmbeddedAndDirectoryHotReloadAndGeneratedStrongTypes_ShouldWorkSeamlessly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocCustomDir_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var parser = new KeyValueLangParser();
            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            // 1. 注册编译期 JSON 内嵌资源 + 自定义 .kvlang 内嵌资源 (fr-FR.kvlang)
            manager.RegisterEmbeddedJsonResources(typeof(TestLang).Assembly, TestLang.ScopeName);
            manager.RegisterEmbeddedResources(
                typeof(TestLang).Assembly,
                TestLang.ScopeName,
                parser,
                resourcePrefix: ".Lang."
            );

            using var lang = TestLang.Create(manager);
            manager.SetCulture("fr-FR");
            Assert.AreEqual("Enregistrer", lang.Common_Save);
            Assert.AreEqual("5 éléments trouvés", lang.Format_Common_FoundItems(5));

            // 2. 注册自定义解析器外部目录 (无后缀点写法 "kv" 也应被规范化为 ".kv") 并测试热重载与坏文件回退
            var frExternalPath = Path.Combine(tempDir, "fr-FR.kv");
            File.WriteAllText(
                frExternalPath,
                """
                $meta.code = fr-FR
                $meta.nativeName = Français (Custom Dir)
                Common.Save = Sauvegarder v1
                """,
                Encoding.UTF8
            );
            // 同目录下的无关扩展名文件不应触发自定义解析器报错
            File.WriteAllText(Path.Combine(tempDir, "ignored.txt"), "not a language pack");

            using var changedSignal = new ManualResetEventSlim(false);
            manager.GetScope(TestLang.ScopeName).CultureChanged += (_, _) => changedSignal.Set();

            using var dirProvider = manager.RegisterDirectory(
                TestLang.ScopeName,
                tempDir,
                parser,
                priority: 100,
                enableHotReload: true
            );

            Assert.AreSame(parser, dirProvider.Parser);
            Assert.IsTrue(dirProvider.IsWatching);
            Assert.AreEqual("Sauvegarder v1", lang.Common_Save);
            Assert.IsEmpty(errors);

            // 热重载写入损坏内容: 应触发 ErrorOccurred 并保留上一版有效译文 "Sauvegarder v1"
            changedSignal.Reset();
            File.WriteAllText(frExternalPath, "corrupted line without equals", Encoding.UTF8);
            Thread.Sleep(350);
            manager.GetScope(TestLang.ScopeName).Reload();
            Assert.AreEqual("Sauvegarder v1", lang.Common_Save);
            Assert.IsNotEmpty(errors);

            // 修复文件内容后热重载应自动恢复为新译文
            changedSignal.Reset();
            File.WriteAllText(
                frExternalPath,
                """
                $meta.code = fr-FR
                Common.Save = Sauvegarder v2
                """,
                Encoding.UTF8
            );
            Assert.IsTrue(
                changedSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected hot-reload notification for custom parser directory."
            );
            Assert.AreEqual("Sauvegarder v2", lang.Common_Save);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void FileLocalizationProvider_SingleFileHotReloadSiblingIsolationAndCorruptionFallback_ShouldWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocSingleFile_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var parser = new KeyValueLangParser();
            var targetPath = Path.Combine(tempDir, "de-DE.kvlang");
            var siblingPath = Path.Combine(tempDir, "other.kvlang");

            File.WriteAllText(
                targetPath,
                """
                $meta.nativeName = Deutsch
                Common.Save = Speichern v1
                """,
                Encoding.UTF8
            );

            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            using var changedSignal = new ManualResetEventSlim(false);
            var scope = manager.GetScope(TestLang.ScopeName);
            using var fileProvider = manager.RegisterFile(
                TestLang.ScopeName,
                targetPath,
                priority: 120,
                parser: parser,
                enableHotReload: true
            );
            scope.CultureChanged += (_, _) => changedSignal.Set();

            manager.SetCulture("de-DE");
            changedSignal.Reset();
            Assert.AreEqual("Speichern v1", scope.Get("Common.Save", "Save"));
            Assert.IsTrue(fileProvider.IsWatching);

            // 修改同目录其他兄弟文件不应影响或污染单文件数据源
            File.WriteAllText(siblingPath, "broken sibling without equals", Encoding.UTF8);
            Thread.Sleep(300);
            Assert.IsEmpty(errors);

            // 损坏目标文件时应保留上一版有效译文
            File.WriteAllText(targetPath, "invalid_line", Encoding.UTF8);
            Thread.Sleep(350);
            scope.Reload();
            Assert.AreEqual("Speichern v1", scope.Get("Common.Save", "Save"));
            Assert.IsNotEmpty(errors);

            // 原子重命名覆盖目标文件应触发热重载更新为 v2
            changedSignal.Reset();
            var tempSwap = Path.Combine(tempDir, "de-DE.kvlang.tmp");
            File.WriteAllText(
                tempSwap,
                """
                $meta.nativeName = Deutsch
                Common.Save = Speichern v2
                """,
                Encoding.UTF8
            );
            File.Delete(targetPath);
            File.Move(tempSwap, targetPath);

            Assert.IsTrue(
                changedSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected single-file hot-reload after atomic rename."
            );
            Assert.AreEqual("Speichern v2", scope.Get("Common.Save", "Save"));

            Assert.IsTrue(manager.UnregisterProvider(fileProvider, dispose: true));
            Assert.IsFalse(fileProvider.IsWatching);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void MemoryLocalizationProvider_LoadFromTextStreamAndFile_WithDefaultAndCustomParser_ShouldWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocMemLoad_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var parser = new KeyValueLangParser();
            var filePath = Path.Combine(tempDir, "ko-KR.kvlang");
            File.WriteAllText(
                filePath,
                """
                $meta.nativeName = 한국어
                Common.Save = 저장
                """,
                Encoding.UTF8
            );

            using var jsonStream = new MemoryStream(
                Encoding.UTF8.GetBytes(
                    """
                    {
                      "$meta": { "code": "es-ES", "nativeName": "Español" },
                      "Common": { "Save": "Guardar" }
                    }
                    """
                )
            );

            var memory = new MemoryLocalizationProvider(TestLang.ScopeName, priority: 90)
                .LoadFromText(
                    """
                    $meta.code = it-IT
                    $meta.nativeName = Italiano
                    Common.Save = Salva
                    """,
                    fallbackCultureCode: "it",
                    parser: parser
                )
                .LoadFromStream(jsonStream, fallbackCultureCode: "es")
                .LoadFromFile(filePath, parser: parser);

            // LoadFromStream 不应关闭调用方传入的流
            Assert.IsTrue(jsonStream.CanRead);

            var manager = new LocalizationManager();
            manager.RegisterProvider(memory);
            using var lang = TestLang.Create(manager);

            manager.SetCulture("it-IT");
            Assert.AreEqual("Salva", lang.Common_Save);

            manager.SetCulture("es-ES");
            Assert.AreEqual("Guardar", lang.Common_Save);

            manager.SetCulture("ko-KR");
            Assert.AreEqual("저장", lang.Common_Save);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void EdgeCases_DirectoryPathAsFile_DotFileFallback_WatcherSelfHealAndEmptyKeys_ShouldHandleSafely()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocEdge_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. 将已存在目录路径误传给 FileLocalizationProvider 应立即抛出 ArgumentException
            Assert.ThrowsExactly<ArgumentException>(() =>
                new FileLocalizationProvider(tempDir, "EdgeScope")
            );

            // 2. 点开头无文件名前缀文件 (如 ".json") 不应因回退代码为空而崩溃
            var dotFile = Path.Combine(tempDir, ".json");
            File.WriteAllText(
                dotFile,
                """
                {
                  "$meta": { "code": "nl-NL", "nativeName": "Nederlands" },
                  "Common": { "Save": "Opslaan" }
                }
                """,
                Encoding.UTF8
            );

            var mem = new MemoryLocalizationProvider("EdgeScope").LoadFromFile(dotFile);
            Assert.AreEqual("Opslaan", mem.LoadTable("nl-NL")?["Common.Save"]);

            // 3. MemoryLocalizationProvider 空键防御与 null 值归一化
            Assert.ThrowsExactly<ArgumentException>(() =>
                mem.AddLanguage(
                    new LanguageMetadata("en", "English"),
                    new Dictionary<string, string> { [""] = "bad" }
                )
            );

            // 4. FileLocalizationProvider Watcher 异常自恢复 + 文件删除后彻底移除缓存译文
            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            using var changedSignal = new ManualResetEventSlim(false);
            using var fileProvider = manager.RegisterFile(
                "EdgeScope",
                dotFile,
                priority: 100,
                enableHotReload: true
            );
            var scope = manager.GetScope("EdgeScope");
            scope.CultureChanged += (_, _) => changedSignal.Set();

            manager.SetCulture("nl-NL");
            Assert.AreEqual("Opslaan", scope.Get("Common.Save", "Fallback"));

            changedSignal.Reset();
            fileProvider.HandleWatcherErrorForTest(new IOException("Simulated watcher overflow"));
            Assert.IsTrue(
                changedSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected trailing reload after FileLocalizationProvider watcher error."
            );
            Assert.IsTrue(fileProvider.IsWatching);
            Assert.IsNotEmpty(errors);

            // 删除单文件后重载应回退到 Fallback (不再保留 _lastGoodPack)
            changedSignal.Reset();
            File.Delete(dotFile);
            Assert.IsTrue(
                changedSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected hot reload when watched single file is deleted."
            );
            Assert.AreEqual("Fallback", scope.Get("Common.Save", "Fallback"));
            Assert.IsEmpty(fileProvider.DiscoverLanguages());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
