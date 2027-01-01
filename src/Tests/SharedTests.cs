public class SharedTests
{
    [Test]
    public async Task WorkedOutOnce()
    {
        var started = 0;
        var answer = new TaskCompletionSource<int>();
        var shared = new Shared<int>();
        var waiting = Enumerable
            .Range(0, 20)
            .Select(_ => shared.Get(Start, default))
            .ToList();
        answer.SetResult(5);

        var answers = await Task.WhenAll(waiting);

        await Assert.That(answers.All(_ => _ == 5)).IsTrue();
        await Assert.That(await shared.Get(Start, default)).IsEqualTo(5);
        await Assert.That(started).IsEqualTo(1);

        Task<int> Start(Cancel cancel)
        {
            started++;
            return answer.Task;
        }
    }

    // A timeout ends as cancelled too. Were it taken for a caller that gave up, it would be asked for
    // without end, and each time would take as long to fail.
    [Test]
    public async Task ATimeoutIsKept()
    {
        var started = 0;
        var shared = new Shared<int>();
        using var source = new CancelSource();

        await Assert.ThrowsAsync<OperationCanceledException>(() => shared.Get(Start, source.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => shared.Get(Start, default));
        await Assert.That(started).IsEqualTo(1);

        async Task<int> Start(Cancel cancel)
        {
            started++;
            await Task.Yield();
            throw new TaskCanceledException("The request took too long.", new TimeoutException());
        }
    }

    // Stopping can mean saving what there is, which has to be over before the caller is told it stopped
    [Test]
    public async Task WhoeverStopsTheWorkWaitsForItToStop()
    {
        var stopped = false;
        var saving = new TaskCompletionSource();
        var shared = new Shared<int>();
        using var source = new CancelSource();
        var one = shared.Get(Start, source.Token);
        var two = shared.Get(Start, source.Token);

        source.Cancel();
        await Task.Delay(20);
        await Assert.That(one.IsCompleted || two.IsCompleted).IsFalse();
        saving.SetResult();

        await Assert.ThrowsAsync<OperationCanceledException>(() => one);
        await Assert.ThrowsAsync<OperationCanceledException>(() => two);
        await Assert.That(stopped).IsTrue();

        async Task<int> Start(Cancel cancel)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancel);
            }
            finally
            {
                await saving.Task;
                stopped = true;
            }

            return 0;
        }
    }
}
