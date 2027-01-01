namespace PackageCheck;

/// <summary>
/// An answer that is worked out once, however many callers ask for it. A failure is kept as well: asking
/// again for every caller would only fail as many times.
/// </summary>
/// <remarks>
/// The work is given the token of whoever asked first. When that caller gives up the work stops, and the
/// next to want the answer, or one who was already waiting for it, starts it again. A request that timed
/// out also ends as cancelled, but nobody gave up on it, so it is a failure like any other.
/// </remarks>
sealed class Shared<T>
{
    readonly Lock gate = new();
    Task<T>? work;
    Cancel starter;

    /// <param name="start">Starts the work. Called only when there is no answer, and none on its way.</param>
    /// <param name="cancel">Gives up on the answer. Others who wait for it still get it.</param>
    public async Task<T> Get(Func<Cancel, Task<T>> start, Cancel cancel)
    {
        while (true)
        {
            var (answer, startedWith) = Current(start, cancel);
            try
            {
                // Those who would stop the work wait for it to have stopped, so that nothing is still
                // running, or half written, once they have been told
                return await (startedWith == cancel ? answer : answer.WaitAsync(cancel));
            }
            catch when (startedWith.IsCancellationRequested && !cancel.IsCancellationRequested)
            {
                // Someone else gave up, and this caller did not
            }
        }
    }

    (Task<T> Answer, Cancel StartedWith) Current(Func<Cancel, Task<T>> start, Cancel cancel)
    {
        lock (gate)
        {
            if (work == null ||
                (work is {IsCompleted: true, IsCompletedSuccessfully: false} && starter.IsCancellationRequested))
            {
                work = start(cancel);
                starter = cancel;
            }

            return (work, starter);
        }
    }
}
