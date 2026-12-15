using System.Runtime.ExceptionServices;

namespace GalaxyCommand.Simulation;

internal static class DeterministicBatchExecution
{
    /// <summary>Evaluates pure inputs in bounded batches and returns outputs or the first failure in input order.</summary>
    internal static T[] Evaluate<T>(int count, int maximumWorkers, int batchSize, Func<int, T> evaluate)
    {
        if (maximumWorkers == 1 || count == 0)
        {
            var serial = new T[count];
            for (int index = 0; index < count; index++) serial[index] = evaluate(index);
            return serial;
        }

        int batches = (count - 1) / batchSize + 1;
        var outputs = new T[batches][];
        var failures = new ExceptionDispatchInfo?[batches];
        Parallel.For(0, batches, new ParallelOptions { MaxDegreeOfParallelism = maximumWorkers }, batch =>
        {
            int start = batch * batchSize;
            int length = Math.Min(batchSize, count - start);
            var local = new T[length];
            for (int offset = 0; offset < length; offset++)
            {
                try { local[offset] = evaluate(start + offset); }
                catch (Exception error)
                {
                    // Completion order cannot select which failure the caller sees.
                    failures[batch] = ExceptionDispatchInfo.Capture(error);
                    return;
                }
            }
            outputs[batch] = local;
        });
        foreach (ExceptionDispatchInfo? failure in failures) failure?.Throw();
        var combined = new T[count];
        for (int batch = 0; batch < batches; batch++) outputs[batch].CopyTo(combined, batch * batchSize);
        return combined;
    }
}
