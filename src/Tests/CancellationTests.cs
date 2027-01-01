/// <summary>
/// An answer is worked out once and shared by everyone who asks for it, and each of those who ask can
/// give up without the others losing it.
/// </summary>
// Long enough for a slow machine, and short of waiting for good when something is wrong
[Timeout(10_000)]
public class CancellationTests
{
    [Test]
    public async Task ACheckThatWasCancelledCanBeAskedForAgain(Cancel cancel)
    {
        using var source = new CancelSource();
        var feed = new FakeFeed
        {
            Answering = (_, token) => Task.Delay(Timeout.Infinite, token)
        };
        var checker = new PackageChecker(feed);
        var cancelled = checker.Check("Acme.Widget", "1.0.0", source.Token);
        await source.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);

        feed.Answering = null;
        var measure = await checker.Check("Acme.Widget", "1.0.0", cancel);

        await Assert.That(measure.Id).IsEqualTo("Acme.Widget");
    }

    [Test]
    public async Task TheFirstToAskGivesUp(Cancel cancel)
    {
        using var first = new CancelSource();
        var checker = new PackageChecker(
            new FakeFeed
            {
                // Only what the first caller started is slow
                Answering = (_, token) => token == first.Token ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask
            });
        var one = checker.Check("Acme.Widget", "1.0.0", first.Token);
        var two = checker.Check("Acme.Widget", "1.0.0", cancel);

        await first.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => one);
        var measure = await two;
        await Assert.That(measure.Id).IsEqualTo("Acme.Widget");
    }

    [Test]
    public async Task OneWhoJoinedGivesUp(Cancel cancel)
    {
        using var second = new CancelSource();
        var answer = new TaskCompletionSource();
        var checker = new PackageChecker(
            new FakeFeed
            {
                Answering = (_, _) => answer.Task
            });
        var one = checker.Check("Acme.Widget", "1.0.0", cancel);
        var two = checker.Check("Acme.Widget", "1.0.0", second.Token);

        await second.CancelAsync();

        // Not given the token of the test, which would end the wait in the way this looks for
        await Assert.ThrowsAsync<OperationCanceledException>(() => two);
        answer.SetResult();
        var measure = await one;
        await Assert.That(measure.Id).IsEqualTo("Acme.Widget");
    }

    // The lists are shared by every package, so here the two callers are not even asking about the same one
    [Test]
    public async Task TheFirstToNeedAListGivesUp(Cancel cancel)
    {
        using var first = new CancelSource();
        var feed = new FakeFeed().Own("Acme.Trap", "Mallory");
        feed.Answering = (_, token) => first.IsCancellationRequested ? Task.CompletedTask : Task.Delay(Timeout.Infinite, token);
        var owners = new MalwareOwners(new FakeMalwareList().Add("MAL-2026-1", "Acme.Trap", "1.0.0"), feed);
        var one = owners.GetListed("alice", first.Token);
        var two = owners.GetListed("Mallory", cancel);

        await first.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => one);
        var listed = await two;
        await Assert.That(listed.Count).IsEqualTo(1);
    }
}
