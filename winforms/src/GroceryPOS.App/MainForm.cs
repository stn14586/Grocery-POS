using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Starter window. The Billing, Purchase, Credit bills and Expenses screens are built
/// next, modelled on vvmbill's BillingForm / PurchaseForm / CustomerAccountsForm / ExpenseForm.
/// </summary>
public sealed class MainForm : Form
{
    public MainForm()
    {
        Text = "Grocery POS";
        WindowState = FormWindowState.Maximized;
        Font = new Font("Segoe UI", 11f);
        KeyPreview = true;

        string shop = "Grocery POS";
        int items = 0, bills = 0;
        using (var con = Db.Connect())
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key='shop_name'";
            shop = cmd.ExecuteScalar() as string ?? shop;
            cmd.CommandText = "SELECT COUNT(*) FROM items";
            items = Convert.ToInt32(cmd.ExecuteScalar());
            cmd.CommandText = "SELECT COUNT(*) FROM sales";
            bills = Convert.ToInt32(cmd.ExecuteScalar());
        }

        Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 16f),
            Text = $"{shop}\n\nDatabase: {Db.DbPath()}\n{items} items, {bills} bills carried over\n\n" +
                   "Billing, Purchase, Credit bills and Expenses screens are being built.\nEsc to close.",
        });
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    }
}
