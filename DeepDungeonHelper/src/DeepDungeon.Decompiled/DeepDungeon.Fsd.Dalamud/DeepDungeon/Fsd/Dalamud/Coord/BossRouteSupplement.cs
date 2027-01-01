#nullable enable
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Owned by the framework thread. Only the immutable request / arena and
// cancellation token cross into the worker. It never owns a planner or input.
internal sealed class BossRouteSupplement : IDisposable
{
    internal readonly record struct Result(EncounterRoute? Route, int Checks, double Milliseconds, string? Error);
    internal sealed record Ticket(long Plan, int Generation, NavigationRequest Request, INavigationGrid? Terrain,
        EncounterRoute? Active, CancellationTokenSource Cancel, Task<Result> Work);

    private Ticket? _job;
    internal bool Pending => _job != null;

    internal bool Start(long plan, int generation, NavigationRequest request, EncounterRoute primary,
        bool capped, INavigationGrid? terrain, EncounterRoute? active)
    {
        if (!capped || !BudgetEscape.Eligible(request, primary) || Safe(active)) return false;
        // A cancelled validation might still be finishing a single geometry
        // query. Do not build a queue of replacements or wait for the worker.
        if (_job != null)
        {
            if (!_job.Work.IsCompleted) return false;
            Release();
        }

        var stop = new CancellationTokenSource();
        var token = stop.Token;
        var work = Task.Run(() => Evaluate(request, primary, terrain, token));
        _job = new(plan, generation, request, terrain, active, stop, work);
        return true;
    }

    private static bool Safe(EncounterRoute? active) =>
        active is { Kind: EncounterRouteKind.Ready, PredictedHits: <= 0, Exposure: <= 0 };

    private static Result Evaluate(NavigationRequest request, EncounterRoute primary,
        INavigationGrid? terrain, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            var candidate = BudgetEscape.ResolveMeasured(request, primary, true, terrain, token, out int checks);
            return new(!token.IsCancellationRequested && candidate.Reason == BudgetEscape.Reason &&
                !ReferenceEquals(candidate, primary) ? candidate : null, checks,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds, null);
        }
        catch (Exception ex)
        {
            // A failed optional calculation cannot change the main plan.
            return new(null, -1, Stopwatch.GetElapsedTime(start).TotalMilliseconds, ex.GetType().Name);
        }
    }

    internal bool TryTake(long plan, int generation, EncounterRoute? active, out Ticket job, out Result result)
    {
        job = null!;
        result = default;
        if (_job is not { } current || !current.Work.IsCompleted) return false;
        bool use = !current.Cancel.IsCancellationRequested && current.Plan == plan &&
            current.Generation == generation && ReferenceEquals(active, current.Active) && !Safe(active);
        Release();
        if (!use || !current.Work.IsCompletedSuccessfully) return false;
        job = current;
        result = current.Work.Result;
        return true;
    }

    internal void Cancel()
    {
        if (_job == null) return;
        _job.Cancel.Cancel();
        if (_job.Work.IsCompleted) Release();
    }

    private void Release()
    {
        _job?.Cancel.Dispose();
        _job = null;
    }

    public void Dispose()
    {
        Cancel();
        // The worker only polls its captured token, even on unload.
        Release();
    }
}
