#:property PublishAot=false
#:project Shared/Shared.csproj

using System.Collections.Concurrent;
using AdamE.Oahu.Hosting;
using ReferenceApp;

var ui = new TestThread();
SynchronizationContext.SetSynchronizationContext(ui);
using var loop = new OahuLoop(ui, ui, ui);
ui.Run(CheckAsync());

static async Task CheckAsync()
{
    // Drive the model independently of either keyboard, including a genuine repeated letter.
    var editor = new Editing();
    editor.Policy.Edit(EditPolicy.Uppercase);
    foreach (var proposal in new[] { "m", "Ma", "MAp", "", "m", "Mm", "MMa", "MMAp" })
    {
        editor.Query.Edit(proposal);
        if (editor.Query.Current != proposal.ToUpperInvariant())
            throw new InvalidOperationException("Search failed to settle the supplied edit.");
    }

    editor.Policy.Edit(EditPolicy.Letters);
    editor.Title.Edit("字");
    editor.Title.Edit("\U00020000");
    editor.Title.Edit("\U000200001");
    editor.Save();
    if (editor.SavedTitle.Current != "\U00020000")
        throw new InvalidOperationException("Expected a supplementary letter to survive a refused digit.");

    var task = new ProjectTask(PlannedTask.Create("studio-example", "Original"), () => { });
    task.BeginEdit();
    task.DraftTitle.Edit("Revised");
    using var stop = new CancellationTokenSource();
    var save = task.Save(false, stop.Token);
    if (task.Phase.Current != EditPhase.Saving)
        throw new InvalidOperationException("Expected an in-flight save.");
    stop.Cancel();
    try
    {
        await save;
        throw new InvalidOperationException("Save swallowed cancellation.");
    }
    catch (OperationCanceledException e) when (e.CancellationToken == stop.Token)
    {
        if (task.Phase.Current != EditPhase.Editing || !task.CanSave.Current ||
            task.Title.Current != "Original" || task.DraftTitle.Current != "Revised")
            throw new InvalidOperationException("Cancellation lost the editable draft.");
    }

    await task.Save(false, CancellationToken.None);
    if (task.Phase.Current != EditPhase.Saved || task.Title.Current != "Revised")
        throw new InvalidOperationException("Retry did not save the draft.");
    Console.WriteLine("PASS uppercase search, supplementary letter, digit refusal, cancellation and retry");
}

// Run the delayed save and its continuation on the same thread as the edits.
sealed class TestThread : SynchronizationContext, IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
{
    private readonly Thread _owner = Thread.CurrentThread;
    private readonly BlockingCollection<Action> _queue = new();
    public bool IsOnThread => Thread.CurrentThread == _owner;
    public bool TryPost(Action action) => _queue.TryAdd(action);
    public override void Post(SendOrPostCallback callback, object? state) => _queue.Add(() => callback(state));
    public void ReportFailure(OahuFailure failure) => throw new InvalidOperationException(failure.ToString());

    public void Run(Task check)
    {
        while (!check.IsCompleted)
        {
            if (!_queue.TryTake(out var action, TimeSpan.FromSeconds(10)))
                throw new TimeoutException("No continuation arrived.");
            action();
        }
        check.GetAwaiter().GetResult();
    }
}
