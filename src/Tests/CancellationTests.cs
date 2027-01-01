/// <summary>
/// An answer is worked out once and shared by everyone who asks for it, and each of those who ask can
/// give up without the others losing it.
/// </summary>
public class CancellationTests
{
    // Long enough for a slow machine, and short of waiting for good when something is wrong
    static readonly TimeSpan patience = TimeSpan.FromSeconds(10);

    [Test]
    public async Task ACheckThatWasCancelledCanBeAskedForAgain()
    {
        using var source = new CancelSource();
        var feed = new FakeFeed
        {
            Answering = (_, cancel) => Task.Delay(Timeout.Infinite, cancel)
        };
        var checker = new PackageChecker(feed);
        var cancelled = checker.Check("Acme.Widget", "1.0.0", source.Token);
        source.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);

        feed.Answering = null;
        var measure = await checker.Check("Acme.Widget", "1.0.0").WaitAsync(patience);

        await Assert.That(measure.Id).IsEqualTo("Acme.Widget");
    }

    [Test]
    public async Task TheFirstToAskGivesUp()
    {
        using var first = new CancelSource();
        using var second = new CancelSource();
        var checker = new PackageChecker(
            new FakeFeed
            {
                // Only what the first caller started is slow
                Answering = (_, cancel) => cancel == first.Token ? Task.Delay(Timeout.Infinite, cancel) : Task.CompletedTask
            });
        var one = checker.Check("Acme.Widget", "1.0.0", first.Token);
        var two = checker.Check("Acme.Widget", "1.0.0", second.Token);

        first.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => one);
        var measure = await two.WaitAsync(patience);
        await Assert.That(measure.Id).IsEqualTo("Acme.Widget");
    }

    [Test]
    public async Task OneWhoJoinedGivesUp()
    {
        using var second = new CancelSource();
        var answer = new TaskCompletionSource();
        var checker = new PackageChecker(
            new FakeFeed
            {
                Answering = (_, _) => answer.Task
            });
        var one = checker.Check("Acme.Widget", "1.0.0");
        var two = checker.Check("Acme.Widget", "1.0.0", second.Token);

        second.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => two.WaitAsync(patience));
        answer.SetResult();
        var measure = await one.WaitAsync(patience);
        await Assert.That(measure.Id).IsEqualTo("Acme.Widget");
    }

    // The lists are shared by every package, so here the two callers are not even asking about the same one
    [Test]
    public async Task TheFirstToNeedAListGivesUp()
    {
        using var first = new CancelSource();
        using var second = new CancelSource();
        var feed = new FakeFeed().Own("Acme.Trap", "Mallory");
        feed.Answering = (_, cancel) => first.IsCancellationRequested ? Task.CompletedTask : Task.Delay(Timeout.Infinite, cancel);
        var owners = new MalwareOwners(new FakeMalwareList().Add("MAL-2026-1", "Acme.Trap", "1.0.0"), feed);
        var one = owners.GetListed("alice", first.Token);
        var two = owners.GetListed("Mallory", second.Token);

        first.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => one);
        var listed = await two.WaitAsync(patience);
        await Assert.That(listed.Count).IsEqualTo(1);
    }
}
