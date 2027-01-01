// スレッド数を変えて、変換の速さを測る
// 使い方: IMChg.Bench <作業フォルダ> [PNG のあるフォルダ。省略するか「-」にすると、作ったものを使う] [avif を付けると、AVIF への変換を自動のスレッド数で測る]
//         IMChg.Bench <作業フォルダ> <圧縮ファイル>
using IMChg.Config;
using IMChg.Conversion;
using IMChg.Imaging;
using IMChg.Tests;
using System.Diagnostics;
using System.IO.Compression;

var work = Path.GetFullPath(args[0]);
var source = args.Length > 1 && args[1] != "-" ? args[1] : Path.Combine(work, "source");
if (source.StartsWith(work) && !Directory.Exists(source))
{
    Directory.CreateDirectory(source);
    Parallel.For(0, 80, i => File.WriteAllBytes(Path.Combine(source, $"{i}.png"), Samples.Image(ImageFormat.Png, 1600, 1200, seed: i)));
}
if (File.Exists(source))
{
    // 圧縮ファイル 1 つの変換を、自動のスレッド数で測る。元のファイルには手を加えず、作業フォルダにコピーして使う
    Directory.CreateDirectory(work);
    var archive = Path.Combine(work, Path.GetFileName(source));
    File.Copy(source, archive, true);
    var config = new AppConfig { SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false, Rules = [new(), new() { Input = ImageFormat.Bmp }] };
    var plan = PlanBuilder.Build([archive], config, default);
    NameResolver.Assign(plan, config.Suffix);
    var cpu = Process.GetCurrentProcess().TotalProcessorTime;
    var result = new ConversionEngine(plan, config).Run(default);
    var used = (Process.GetCurrentProcess().TotalProcessorTime - cpu) / result.Elapsed;
    Console.WriteLine($"{Path.GetFileName(archive)}: {result.Count(ItemStatus.Converted)} 件、{result.Elapsed.TotalSeconds:0.00} 秒、使ったコア {used:0.0}、メモリ {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB {string.Join(" ", plan.Errors)}{string.Join(" ", plan.Units.Select(x => x.Message))}");
    File.Delete(archive);
    foreach (var unit in plan.Units)
        File.Delete(unit.ArchiveOutputPath);
    return;
}
var avif = args.Length > 2 && args[2] == "avif";
var folder = Path.Combine(work, "run");
var zip = Path.Combine(work, "run.zip");

var counts = new List<int> { 1, Environment.ProcessorCount / 4, Environment.ProcessorCount / 2, Environment.ProcessorCount * 3 / 4, Environment.ProcessorCount, Environment.ProcessorCount * 3 / 2 };
if (avif)
    counts = [AppConfig.AutoThreads];
Console.WriteLine("対象\tスレッド\t秒\t件/秒\t使ったコア\tメモリ(MB)");
foreach (var useZip in avif ? new[] { false } : [false, true])
{
    // 1 スレッドは時間がかかるため、フォルダだけで測る。順番の影響を減らすため、往復して速いほうを採る
    var targets = counts.Where(x => !useZip || x > 1).ToList();
    var best = targets.ToDictionary(x => x, _ => double.MaxValue);
    var count = 0;
    var cores = new Dictionary<int, double>();
    foreach (var threads in targets.Concat(targets.AsEnumerable().Reverse().Where(x => x > 1)))
    {
        Cleanup();
        Directory.CreateDirectory(folder);
        if (useZip)
            ZipFile.CreateFromDirectory(source, zip, CompressionLevel.NoCompression, false);
        else
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));

        var config = new AppConfig { Threads = threads, SkipIfNotSmaller = false, SkipArchiveIfNotSmaller = false };
        if (avif)
            config.Rules = [new() { Output = ImageFormat.Avif, Quality = 75 }];
        var plan = PlanBuilder.Build([useZip ? zip : folder], config, default);
        NameResolver.Assign(plan, config.Suffix);
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        var result = new ConversionEngine(plan, config).Run(default);
        cores[threads] = (Process.GetCurrentProcess().TotalProcessorTime - cpu) / watch.Elapsed;
        best[threads] = Math.Min(best[threads], watch.Elapsed.TotalSeconds);
        count = result.Count(ItemStatus.Converted);
    }
    foreach (var (threads, seconds) in best)
        Console.WriteLine($"{(useZip ? "ZIP" : "フォルダ")}\t{threads}\t{seconds:0.00}\t{count / seconds:0.0}\t{cores[threads]:0.0}\t{Process.GetCurrentProcess().PeakWorkingSet64 >> 20}");
}
Cleanup();

void Cleanup()
{
    if (Directory.Exists(folder))
        Directory.Delete(folder, true);
    foreach (var path in new[] { zip, Path.Combine(work, "run_conv.zip") })
        File.Delete(path);
}
