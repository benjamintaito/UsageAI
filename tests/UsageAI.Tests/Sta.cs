using System.Runtime.ExceptionServices;

// WinForms controls belong to the thread that creates them; run one test at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace UsageAI.Tests;

/// <summary>
/// Runs a test body on a single-threaded-apartment thread, which is what
/// WinForms expects and what xUnit's worker threads are not.
/// </summary>
internal static class Sta
{
    public static void Run(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
