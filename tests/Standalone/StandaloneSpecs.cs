using System.Numerics;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

internal static class StandaloneSpecs
{
    public static void Run()
    {
        int passed = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            passed++;
            Console.WriteLine("PASS " + name);
        }
        var host = new OfflineHost();
        using (var adapter = host.Load())
        {
            if (host.Warnings.Count > 0) throw new Exception(host.Warnings[0]);
            Check(host.Registrations == 26 && host.Status()["mode"].Equals("standalone"), "Navex-only inventory");
            var ready = host.Fn<Func<bool>>("Nav.IsReady");
            var request = host.Fn<Func<Vector3,Vector3,bool,Route>>("Nav.Pathfind");
            var move = host.Fn<Func<Vector3,bool,bool>>("SimpleMove.PathfindAndMoveTo");
            Check(ready(), "standalone readiness without a native subscriber");
            var path = request(Vector3.Zero, Vector3.One, false);
            host.Tick();
            Check(path.IsCompletedSuccessfully && path.Result.Single() == Vector3.One, "successful path without native code");
            Check(move(Vector3.One, false) && host.Current != 0, "move without native code");
            Check(!host.Fn<Func<bool>>("Nav.Rebuild")() && host.Ready, "do not rebuild over a move");
            host.Act<Action>("Path.Stop")();
            host.Tick();
            Check(host.Current == 0, "release owned move");
            Check(host.Fn<Func<bool>>("Nav.Reload")() && !ready(), "reload invalidates same-frame readiness");
            Check(host.Fn<Func<float>>("Nav.BuildProgress")() == .6f, "progress from active Navex stage");
            Check(!move(Vector3.One, false) && request(Vector3.Zero,Vector3.One,false).IsFaulted,
                "missing map fails cleanly");
            host.Ready = true;
            host.Tick();
            var pending = request(Vector3.Zero, Vector3.One, false);
            Check(move(Vector3.One,false), "simultaneous move and path");
            host.Transition = true;
            host.Tick();
            Check(!ready() && pending.IsCanceled && host.Current == 0 && !move(Vector3.One,false),
                "zone transition cancels old activity, even when Navex reports ready");
            host.Transition = false;
            host.Tick();
            Check(ready(), "ready after zone transition");
            host.Act<Action<float>>("Path.SetTolerance")(.75f);
            Check(move(Vector3.One,false), "move before soft disable");
            host.Act<Action<bool>>("Path.SetMovementAllowed")(false);
            host.Command("standalone off");
            Check(!ready() && host.Registrations == 26 && !move(Vector3.One, false), "draining with stop handlers intact");
            host.Act<Action>("Path.Stop")();
            host.Tick();
            Check(host.Registrations == 0 && host.Current == 0, "drained and detached");
            host.Command("standalone on");
            Check(host.Registrations == 26 && host.Warnings.Count == 0, "reenable without native code");
            Check(host.Fn<Func<bool>>("Path.GetMovementAllowed")() && host.Fn<Func<float>>("Path.GetTolerance")() == .25f,
                "reset standalone pause and tolerance after draining");
        }
        Check(host.Registrations == 0 && host.Channel("NavAdapter.MCP.Status").Func == null, "dispose removes owned gates");
        var nativeMissing = new OfflineHost();
        nativeMissing.Config.Standalone = false;
        nativeMissing.Config.PreferNavex = true;
        using (nativeMissing.Load())
            Check(nativeMissing.Registrations == 0, "standalone requires opt-in");
        foreach (var missing in new[] { "Navex.Nav.IsReady", "Navex.Plan.Release" })
        {
            var incompatible = new OfflineHost { MissingIpc = missing };
            using (incompatible.Load())
                Check(incompatible.Registrations == 0 && incompatible.Warnings.Single().Contains(missing),
                    "do not advertise incomplete Navex API " + missing);
        }
        var conflict = new OfflineHost();
        Func<bool> foreign = () => false;
        var occupied = conflict.Channel("vnavmesh.Nav.IsReady");
        occupied.Func = foreign;
        using (conflict.Load())
            Check(conflict.Registrations == 1 && ReferenceEquals(occupied.Func, foreign)
                && conflict.Status()["mode"].Equals("conflict"), "rollback on final gate conflict");
        Console.WriteLine($"{passed} offline checks passed");
    }
}
