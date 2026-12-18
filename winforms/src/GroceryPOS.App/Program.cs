using GroceryPOS.Core;

namespace GroceryPOS.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // --check <folder>: drives the billing keys on a throwaway pos.db in that folder (never the shop's)
        if (args.Length == 2 && args[0] == "--check") return Check.Run(args[1]);
        Db.DailyBackup();
        using (var con = Db.Connect()) Db.Init(con); // same pos.db as the web app; adds nothing it already has
        Phone.Start();
        try { Application.Run(new BillingForm()); }
        finally { Phone.Stop(); }
        return 0;
    }
}

/// <summary>The VSV Bill phone app's service (port 8765), running while this app is open.</summary>
static class Phone
{
    static PhoneServer? _server;
    public static string? Problem { get; private set; }
    public static bool Running => _server != null;

    public static void Start()
    {
        try { _server = PhoneServer.StartAsync().GetAwaiter().GetResult(); Problem = null; }
        catch (Exception ex)
        {
            _server = null;
            Problem = ex is IOException || ex.InnerException is System.Net.Sockets.SocketException
                ? $"Port {PhoneServer.DefaultPort} is used by another program (is the old Grocery POS still running?)"
                : ex.Message;
        }
    }

    public static void Stop()
    {
        try { _server?.DisposeAsync().AsTask().Wait(3000); } catch { }
        _server = null;
    }

    /// <summary>"192.168.137.1:8765" lines for the Settings screen.</summary>
    public static string Status() =>
        Running
            ? "On. In the phone app type: " + string.Join("  or  ", PhoneServer.LanAddresses().Select(ip => $"{ip}:{PhoneServer.DefaultPort}"))
            : "Not running: " + (Problem ?? "stopped");
}
