using System.Runtime.ExceptionServices;

namespace Capsule.Build;

internal static class Concurrently
{
    /// <summary>Runs <paramref name="body"/> once for each index below <paramref name="count"/>, at most <paramref name="degree"/> at once.</summary>
    /// <remarks>
    /// Every index runs at any degree, and a degree of 1 runs them in order on the calling thread. One
    /// failure is rethrown as thrown, and several as one <see cref="AggregateException"/> holding each in
    /// index order.
    /// </remarks>
    internal static void For(int count, int degree, Action<int> body)
    {
        Exception?[] failures = new Exception?[count];
        void Run(int i)
        {
            try
            {
                body(i);
            }
            catch (Exception ex)
            {
                failures[i] = ex;
            }
        }

        if (degree <= 1 || count <= 1)
        {
            for (int i = 0; i < count; i++)
            {
                Run(i);
            }
        }
        else
        {
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = degree }, Run);
        }

        Exception[] failed = [.. failures.OfType<Exception>()];
        if (failed.Length == 1)
        {
            ExceptionDispatchInfo.Throw(failed[0]);
        }

        if (failed.Length > 1)
        {
            throw new AggregateException(failed);
        }
    }
}
