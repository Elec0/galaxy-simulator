namespace GalaxyCommand.Simulation;

/// <summary>Explicit opt-in tuning for pure interaction evaluation on bounded shared-thread-pool batches.</summary>
public sealed class InteractionBatchExecution
{
    /// <summary>Requires positive worker capacity and batch size. One worker uses the serial reference loop.</summary>
    public InteractionBatchExecution(int maximumWorkers, int batchSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWorkers);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        MaximumWorkers = maximumWorkers;
        BatchSize = batchSize;
    }

    public int MaximumWorkers { get; }
    public int BatchSize { get; }

    /// <summary>
    /// Runs only internal pure evaluations into private batch buffers. Join precedes ordered
    /// publication; the first failed input in caller order is rethrown with its original stack.
    /// No partial output escapes. The serial path stops directly at its first failure.
    /// </summary>
    internal T[] Evaluate<T>(int count, Func<int, T> evaluate) =>
        DeterministicBatchExecution.Evaluate(count, MaximumWorkers, BatchSize, evaluate);
}
