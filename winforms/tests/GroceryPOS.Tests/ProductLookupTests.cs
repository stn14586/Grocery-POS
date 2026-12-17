using System.Net;
using GroceryPOS.Core;

namespace GroceryPOS.Tests;

public class ProductLookupTests
{
    [Fact]
    public void Found_product_gets_a_shelf_name_with_brand_and_size()
    {
        var i = ProductLookup.Parse("""{"code":"8901030865237","product":{"brands":"kissan","product_name":"Tomato Ketchup","product_quantity":1200,"product_quantity_unit":"g","quantity":"weight: 1.2 kg"},"status":1}""")!;
        Assert.Equal(("Kissan Tomato Ketchup 1.2kg", "Kissan", 1.2, "kg"), (i.Name, i.Brand, i.NetQty, i.Unit));
    }

    [Fact]
    public void Lowercase_name_is_tidied_and_unknown_size_left_out()
    {
        var i = ProductLookup.Parse("""{"product":{"brands":"Nestlé","product_name":"maggi","quantity":"70"},"status":1}""")!;
        Assert.Equal(("Nestlé Maggi", null, null), (i.Name, i.NetQty, i.Unit));
        var n = ProductLookup.Parse("""{"product":{"brands":"Ferrero, Nutella","product_name_en":"Nutella","product_quantity":"400","product_quantity_unit":"g"},"status":1}""")!;
        Assert.Equal(("Ferrero Nutella 400g", "Ferrero", 400.0, "g"), (n.Name, n.Brand, n.NetQty, n.Unit));
    }

    [Fact]
    public void Not_found_or_nameless_is_null()
    {
        Assert.Null(ProductLookup.Parse("""{"code":"1","status":0,"status_verbose":"product not found"}"""));
        Assert.Null(ProductLookup.Parse("""{"product":{"brands":"X"},"status":1}"""));
    }

    sealed class Fake(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public string? Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Asked = r.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Lookup_sends_only_the_barcode_and_reports_not_found()
    {
        var fake = new Fake(HttpStatusCode.NotFound, """{"status":0}""");
        ProductLookup.Handler = fake;
        try
        {
            var r = await ProductLookup.FindAsync("8901058851427");
            Assert.Null(r.Info);
            Assert.Contains("Not listed", r.Message);
            Assert.StartsWith("https://world.openfoodfacts.org/api/v2/product/8901058851427.json?", fake.Asked);
            var bad = await ProductLookup.FindAsync("8901058851428");                    // misread: not even asked
            Assert.Contains("check digit", bad.Message);
            Assert.Null((await ProductLookup.FindAsync("42")).Info);                      // a PLU is not looked up
        }
        finally { ProductLookup.Handler = null; }
    }
}
