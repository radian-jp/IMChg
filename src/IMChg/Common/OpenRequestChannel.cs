using IMChg.Config;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace IMChg.Common;

/// <summary>
/// 起動時に渡されたファイルやフォルダを、起動中の IMChg に送る通り道。同じ利用者の、同じサインインの中だけで使える
/// </summary>
/// <remarks>IMV の「IMChgに送る」などで続けて渡されたときに、ウィンドウを増やさず、1 つの一覧に集める</remarks>
public sealed class OpenRequestChannel : IDisposable
{
    /// <summary>これより長いものは受け付けない（起動時に渡せるのは、合計で 32767 文字まで）</summary>
    private const int MaxBytes = 32767 * 3;

    /// <summary>応答のない相手を待つ時間</summary>
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(3);

    private const byte Accepted = 1;
    private const char Separator = '\0';

    private readonly string _name;

    /// <summary>受け付けている間だけ存在する目印。受け付ける相手がいないときに、接続を試して待たないようにする</summary>
    private readonly EventWaitHandle _mark;

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private readonly List<string[]> _pending = [];
    private Action<string[]>? _handler;

    private OpenRequestChannel(string name)
    {
        _name = name;
        var server = CreateServer();
        _mark = new EventWaitHandle(false, EventResetMode.ManualReset, MarkName(name));
        _ = ListenAsync(server);
    }

    /// <summary>通り道の名前。環境変数で設定の保存先を変えたものは別の名前にし、動作確認のファイルが、利用者の IMChg に渡らないようにする</summary>
    private static string DefaultName
    {
        get
        {
            var name = $"RadianTools.IMChg.Open.{Process.GetCurrentProcess().SessionId}";
            return Environment.GetEnvironmentVariable(AppConfig.FolderVariable) is { Length: > 0 }
                ? $"{name}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppConfig.Folder.ToUpperInvariant())))[..16]}"
                : name;
        }
    }

    private static string MarkName(string name) => $@"Local\{name}";

    /// <summary>
    /// 起動中の IMChg にパスを送る。起動中の IMChg がなければ、受け付けを始める。
    /// </summary>
    /// <param name="paths">登録するファイルかフォルダの完全なパス。渡されていない場合は空（受け付けだけを始める）</param>
    /// <param name="channel">始めた受け付け。始められなかった場合は null</param>
    /// <param name="name">通り道の名前。テストで変える</param>
    /// <returns>起動中の IMChg が受け取った場合は true</returns>
    public static bool SendOrListen(IReadOnlyCollection<string> paths, out OpenRequestChannel? channel, string? name = null)
    {
        name ??= DefaultName;
        channel = null;
        try
        {
            // 続けて送られると、同時に起動されることがある。先のものが受け付けを始めるまで、ほかを待たせる
            using var mutex = new Mutex(false, MarkName(name) + ".Start");
            var owned = false;
            try
            {
                try
                {
                    owned = mutex.WaitOne(_timeout);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }

                if (paths.Count > 0 && Send(name, paths))
                    return true;

                channel = new OpenRequestChannel(name);
            }
            finally
            {
                if (owned)
                    mutex.ReleaseMutex();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // 管理者として起動した IMChg がある場合など。別に起動する
        }
        return false;
    }

    private static bool Send(string name, IReadOnlyCollection<string> paths)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(MarkName(name), out var mark))
                return false;
            mark.Dispose();

            using var client = new NamedPipeClientStream(
                ".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(_timeout);

            using var timeout = new CancellationTokenSource(_timeout);
            return Task.Run(() => ExchangeAsync(client, paths, timeout.Token)).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            // 終了する途中の場合など
            return false;
        }
    }

    private static async Task<bool> ExchangeAsync(Stream stream, IReadOnlyCollection<string> paths, CancellationToken token)
    {
        // パスに使えない文字で区切る
        var body = Encoding.UTF8.GetBytes(string.Join(Separator, paths));
        await stream.WriteAsync(BitConverter.GetBytes(body.Length), token);
        await stream.WriteAsync(body, token);

        var reply = new byte[1];
        return await stream.ReadAsync(reply, token) == 1 && reply[0] == Accepted;
    }

    /// <summary>
    /// 受け取ったパスの処理を始める。それまでに受け取ったものも渡す。
    /// </summary>
    /// <param name="handler">パスを受け取る処理。画面とは別のスレッドから呼び出されることがある</param>
    public void Start(Action<string[]> handler)
    {
        lock (_lock)
        {
            _handler = handler;
            foreach (var paths in _pending)
                handler(paths);
            _pending.Clear();
        }
    }

    private NamedPipeServerStream CreateServer() => new(
        _name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenAsync(NamedPipeServerStream server)
    {
        try
        {
            while (true)
            {
                await using (server)
                {
                    await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    await ReceiveAsync(server).ConfigureAwait(false);
                }
                server = CreateServer();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Shared.Error($"ほかの IMChg からの受け付けを終了しました。\n{ex}");
            _mark.Dispose();
        }
    }

    private async Task ReceiveAsync(NamedPipeServerStream server)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(_timeout);
        try
        {
            var header = new byte[sizeof(int)];
            await server.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
            var length = BitConverter.ToInt32(header);
            if (length is <= 0 or > MaxBytes)
                return;

            var body = new byte[length];
            await server.ReadExactlyAsync(body, timeout.Token).ConfigureAwait(false);
            await server.WriteAsync(new[] { Accepted }, timeout.Token).ConfigureAwait(false);

            var paths = Encoding.UTF8.GetString(body).Split(Separator);
            lock (_lock)
            {
                if (_handler != null)
                    _handler(paths);
                else
                    _pending.Add(paths);
            }

            // 相手が応答を読み終わる前に切断しない
            await server.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !_stop.IsCancellationRequested))
        {
            // 途中で切れた相手や、応答のない相手は無視し、次を待つ
        }
    }

    /// <summary>
    /// 受け付けをやめる。この後に送られたものは、送った側の IMChg で登録される。
    /// </summary>
    public void Dispose()
    {
        _mark.Dispose();
        _stop.Cancel();
    }
}
