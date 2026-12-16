using GroceryPOS.Core;

namespace GroceryPOS.App;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Db.DailyBackup();
        using (var con = Db.Connect()) Db.Init(con); // same pos.db as the web app; adds nothing it already has
        Application.Run(new MainForm());
    }
}
