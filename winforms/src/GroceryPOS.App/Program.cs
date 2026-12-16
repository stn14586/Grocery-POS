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
        Application.Run(new BillingForm());
        return 0;
    }
}
