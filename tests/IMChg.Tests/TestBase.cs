using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using IMChg.Config;
using IMChg.Conversion;
using System.IO.Compression;
using System.Text;

[assembly: DoNotParallelize]

namespace IMChg.Tests;

[TestClass]
public static class TestSetup
{
    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            Dispatcher.UIThread.Post(ready.Set);
            Dispatcher.UIThread.MainLoop(CancellationToken.None);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(ready.Wait(TimeSpan.FromSeconds(30)));
    }
}

/// <summary>テストごとに一時フォルダを用意する。ファイルは必ずこの中に作る</summary>
public abstract class TestBase
{
    protected string Folder { get; private set; } = "";

    [TestInitialize]
    public void CreateFolder() => Folder = Directory.CreateTempSubdirectory("IMChg.Tests_").FullName;

    [TestCleanup]
    public void DeleteFolder() => Directory.Delete(Folder, recursive: true);

    protected static Task RunOnUI(Func<Task> action) => Dispatcher.UIThread.InvokeAsync(action).WaitAsync(TimeSpan.FromSeconds(30));

    protected string WriteFile(string relativePath, byte[] data)
    {
        var path = Path.Combine(Folder, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    protected string WriteZip(string relativePath, CompressionLevel level, params (string Name, byte[] Data)[] entries)
    {
        var path = Path.Combine(Folder, relativePath);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create, Encoding.GetEncoding(932));
        foreach (var (name, data) in entries)
        {
            var entry = archive.CreateEntry(name, level);
            entry.LastWriteTime = new DateTime(2020, 1, 2, 3, 4, 6);
            using var stream = entry.Open();
            stream.Write(data);
        }
        return path;
    }

    protected string[] FileNames() => [.. Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories).Select(x => Path.GetRelativePath(Folder, x)).Order(StringComparer.Ordinal)];

    private protected static (ConversionPlan Plan, List<PlanItem> Conflicts) Plan(AppConfig config, params string[] paths)
    {
        var plan = PlanBuilder.Build(paths, config, CancellationToken.None);
        return (plan, NameResolver.Assign(plan, config.Suffix));
    }

    private protected static ConversionResult Convert(AppConfig config, params string[] paths)
        => new ConversionEngine(Plan(config, paths).Plan, config).Run(CancellationToken.None);

    private protected static PlanItem Item(ConversionResult result, string name)
        => result.Plan.Units.SelectMany(x => x.Items).Single(x => x.SourceName == name);
}
