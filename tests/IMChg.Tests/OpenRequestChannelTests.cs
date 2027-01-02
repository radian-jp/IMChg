using IMChg.Common;
using System.Collections.Concurrent;

namespace IMChg.Tests;

[TestClass]
public class OpenRequestChannelTests
{
    private readonly string _name = $"IMChg.Tests.{Guid.NewGuid():N}";
    private readonly BlockingCollection<string[]> _received = [];

    private string[] Take()
    {
        Assert.IsTrue(_received.TryTake(out var paths, TimeSpan.FromSeconds(10)));
        return paths!;
    }

    private bool SendOrListen(string[] paths, out OpenRequestChannel? channel) => OpenRequestChannel.SendOrListen(paths, out channel, _name);

    [TestMethod]
    public void 起動中のものがなければ受け付けを始めあれば渡す()
    {
        Assert.IsFalse(SendOrListen([@"C:\1.png"], out var channel));
        using (channel)
        {
            // 画面の準備ができる前に渡されたものも、後で受け取る
            string[] paths = [@"C:\写真 😀", @"C:\a;b,c.zip"];
            Assert.IsTrue(SendOrListen(paths, out var none));
            Assert.IsNull(none);
            channel!.Start(_received.Add);
            CollectionAssert.AreEqual(paths, Take());

            string[] many = [.. Enumerable.Range(0, 300).Select(x => $@"C:\{new string('あ', 90)}{x}.png")];
            Assert.IsTrue(SendOrListen(many, out _));
            CollectionAssert.AreEqual(many, Take());

            // ファイルを渡さずに起動した場合は、もう 1 つ起動する
            Assert.IsFalse(SendOrListen([], out var second));
            Assert.IsNotNull(second);
            second.Dispose();
        }

        // 終了した後は、送った側で登録する
        Assert.IsFalse(SendOrListen([@"C:\3.png"], out channel));
        Assert.IsNotNull(channel);
        channel.Dispose();
    }

    [TestMethod]
    public void 同時に起動しても1つだけが受け付ける()
    {
        var channels = new ConcurrentBag<OpenRequestChannel>();
        var threads = Enumerable.Range(0, 8).Select(i => new Thread(() =>
        {
            if (!SendOrListen([i.ToString()], out var channel))
            {
                channels.Add(channel!);
                channel!.Start(_received.Add);
            }
        })).ToList();
        threads.ForEach(x => x.Start());
        threads.ForEach(x => x.Join());

        Assert.HasCount(1, channels);
        Assert.HasCount(7, Enumerable.Range(0, 7).Select(_ => Take().Single()).Distinct().ToList());
        channels.Single().Dispose();
    }
}
