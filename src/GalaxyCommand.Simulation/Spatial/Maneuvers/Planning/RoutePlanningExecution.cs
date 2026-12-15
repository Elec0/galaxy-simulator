using System.Diagnostics.CodeAnalysis;

namespace GalaxyCommand.Simulation;

/// <summary>Bounds background execution for groups of independent route solves.</summary>
public sealed class RoutePlanningExecution
{
    /// <summary>Requires positive worker capacity and batch size. One worker evaluates serially in the background.</summary>
    public RoutePlanningExecution(int maximumWorkers, int batchSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWorkers);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        MaximumWorkers = maximumWorkers;
        BatchSize = batchSize;
    }

    public int MaximumWorkers { get; }
    public int BatchSize { get; }

    /// <summary>Runs a batch away from the owner. Cancellation skips solves that have not started.</summary>
    internal RoutePlanningBatch<TResult> Start<TInput, TResult>(TInput[] inputs, Func<TInput, TResult> solve) =>
        new(cancellation => DeterministicBatchExecution.Evaluate(inputs.Length, MaximumWorkers, BatchSize, index =>
        {
            cancellation.ThrowIfCancellationRequested();
            return solve(inputs[index]);
        }));
}

/// <summary>Owns pure background work through collection or abandonment by the simulation owner.</summary>
internal sealed class RoutePlanningBatch<TResult> : IDisposable
{
    private CancellationTokenSource? _cancellation = new();
    private readonly Task<TResult[]> _task;

    internal RoutePlanningBatch(Func<CancellationToken, TResult[]> evaluate)
    {
        CancellationToken token = _cancellation!.Token;
        _task = Task.Run(() => evaluate(token));
    }

    /// <summary>Returns every result in input order once available without waiting for a worker.</summary>
    internal bool TryRead([NotNullWhen(true)] out TResult[]? results)
    {
        results = _task.IsCompleted ? _task.GetAwaiter().GetResult() : null;
        return results is not null;
    }

    /// <summary>Cancels unstarted solves and observes faults when the owner abandons the work.</summary>
    public void Dispose()
    {
        if (_cancellation is not { } cancellation) return;
        _cancellation = null;
        if (!_task.IsCompletedSuccessfully)
        {
            cancellation.Cancel();
            _ = _task.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        cancellation.Dispose();
    }
}
