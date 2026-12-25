// Electronic invoices (#2555): UBL and CII XML → a table of the lines (CSV) and a page to read (TXT, DOCX, …). The invoices
// are built here; both spellings of the same one must give the same table. Other XML, and an invoice as data, convert as
// before.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Data;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Tests;

public class EInvoiceTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Ubl = "urn:oasis:names:specification:ubl:schema:xsd:";
    private const string Cii = "urn:un:unece:uncefact:data:standard:";

    private const string UblLines = """
        <a:InvoiceLine>
          <b:ID>1</b:ID><b:InvoicedQuantity unitCode="C62">10</b:InvoicedQuantity><b:LineExtensionAmount currencyID="EUR">2180.5</b:LineExtensionAmount>
          <a:Item><b:Name>Office chair</b:Name><a:SellersItemIdentification><b:ID>007</b:ID></a:SellersItemIdentification>
            <a:ClassifiedTaxCategory><b:ID>S</b:ID><b:Percent>19</b:Percent><a:TaxScheme><b:ID>VAT</b:ID></a:TaxScheme></a:ClassifiedTaxCategory></a:Item>
          <a:Price><b:PriceAmount currencyID="EUR">218.05</b:PriceAmount></a:Price>
        </a:InvoiceLine>
        <a:InvoiceLine>
          <b:ID>2</b:ID><b:InvoicedQuantity unitCode="H87">250</b:InvoicedQuantity><b:LineExtensionAmount currencyID="EUR">30</b:LineExtensionAmount>
          <a:Item><b:Name>Screws, M4</b:Name>
            <a:ClassifiedTaxCategory><b:ID>AE</b:ID><b:Percent>0</b:Percent><a:TaxScheme><b:ID>VAT</b:ID></a:TaxScheme></a:ClassifiedTaxCategory></a:Item>
          <a:Price><b:PriceAmount currencyID="EUR">12.000</b:PriceAmount><b:BaseQuantity unitCode="H87">100</b:BaseQuantity></a:Price>
        </a:InvoiceLine>
        """;

    /// <summary>A UBL invoice whose lines, less the discount, come to 2200.5 without VAT.</summary>
    private static string UblInvoice(string lines = UblLines, string extra = "", string total = "2200.5", string seller = "Seller GmbH") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <u:Invoice xmlns:u="{Ubl}Invoice-2" xmlns:a="{Ubl}CommonAggregateComponents-2" xmlns:b="{Ubl}CommonBasicComponents-2">
          <b:ID>R-42</b:ID><b:IssueDate>2026-06-27</b:IssueDate><b:InvoiceTypeCode>380</b:InvoiceTypeCode>
          <b:DocumentCurrencyCode>EUR</b:DocumentCurrencyCode>{extra}
          <a:AccountingSupplierParty><a:Party>
            <a:PartyTaxScheme><b:CompanyID>DE123456789</b:CompanyID><a:TaxScheme><b:ID>VAT</b:ID></a:TaxScheme></a:PartyTaxScheme>
            <a:PartyLegalEntity><b:RegistrationName>{seller}</b:RegistrationName></a:PartyLegalEntity></a:Party></a:AccountingSupplierParty>
          <a:AccountingCustomerParty><a:Party><a:PartyLegalEntity><b:RegistrationName>Buyer &amp; Sons</b:RegistrationName></a:PartyLegalEntity></a:Party></a:AccountingCustomerParty>
          <a:AllowanceCharge><b:ChargeIndicator>false</b:ChargeIndicator><b:AllowanceChargeReason>Discount</b:AllowanceChargeReason><b:Amount currencyID="EUR">10.0</b:Amount>
            <a:TaxCategory><b:ID>S</b:ID><b:Percent>19</b:Percent><a:TaxScheme><b:ID>VAT</b:ID></a:TaxScheme></a:TaxCategory></a:AllowanceCharge>
          <a:TaxTotal><b:TaxAmount currencyID="EUR">412.4</b:TaxAmount></a:TaxTotal>
          <a:TaxTotal><b:TaxAmount currencyID="SEK">4536.4</b:TaxAmount></a:TaxTotal>
          <a:LegalMonetaryTotal><b:TaxExclusiveAmount currencyID="EUR">{total}</b:TaxExclusiveAmount><b:PayableAmount currencyID="EUR">2612.9</b:PayableAmount></a:LegalMonetaryTotal>
          {lines}
        </u:Invoice>
        """;

    /// <summary>The same invoice in the CII spelling.</summary>
    private const string CiiInvoice = $"""
        <r:CrossIndustryInvoice xmlns:r="{Cii}CrossIndustryInvoice:100" xmlns="{Cii}ReusableAggregateBusinessInformationEntity:100" xmlns:t="{Cii}UnqualifiedDataType:100">
          <r:ExchangedDocument><ID>R-42</ID><TypeCode>380</TypeCode><IssueDateTime><t:DateTimeString format="102">20260627</t:DateTimeString></IssueDateTime></r:ExchangedDocument>
          <r:SupplyChainTradeTransaction>
            <IncludedSupplyChainTradeLineItem>
              <AssociatedDocumentLineDocument><LineID>1</LineID></AssociatedDocumentLineDocument>
              <SpecifiedTradeProduct><SellerAssignedID>007</SellerAssignedID><Name>Office chair</Name></SpecifiedTradeProduct>
              <SpecifiedLineTradeAgreement><NetPriceProductTradePrice><ChargeAmount>218.05</ChargeAmount></NetPriceProductTradePrice></SpecifiedLineTradeAgreement>
              <SpecifiedLineTradeDelivery><BilledQuantity unitCode="C62">10</BilledQuantity></SpecifiedLineTradeDelivery>
              <SpecifiedLineTradeSettlement><ApplicableTradeTax><TypeCode>VAT</TypeCode><CategoryCode>S</CategoryCode><RateApplicablePercent>19</RateApplicablePercent></ApplicableTradeTax>
                <SpecifiedTradeSettlementLineMonetarySummation><LineTotalAmount>2180.5</LineTotalAmount></SpecifiedTradeSettlementLineMonetarySummation></SpecifiedLineTradeSettlement>
            </IncludedSupplyChainTradeLineItem>
            <IncludedSupplyChainTradeLineItem>
              <AssociatedDocumentLineDocument><LineID>2</LineID></AssociatedDocumentLineDocument>
              <SpecifiedTradeProduct><Name>Screws, M4</Name></SpecifiedTradeProduct>
              <SpecifiedLineTradeAgreement><NetPriceProductTradePrice><ChargeAmount>12.000</ChargeAmount><BasisQuantity unitCode="H87">100</BasisQuantity></NetPriceProductTradePrice></SpecifiedLineTradeAgreement>
              <SpecifiedLineTradeDelivery><BilledQuantity unitCode="H87">250</BilledQuantity></SpecifiedLineTradeDelivery>
              <SpecifiedLineTradeSettlement><ApplicableTradeTax><TypeCode>VAT</TypeCode><CategoryCode>AE</CategoryCode><RateApplicablePercent>0</RateApplicablePercent></ApplicableTradeTax>
                <SpecifiedTradeSettlementLineMonetarySummation><LineTotalAmount>30</LineTotalAmount></SpecifiedTradeSettlementLineMonetarySummation></SpecifiedLineTradeSettlement>
            </IncludedSupplyChainTradeLineItem>
            <ApplicableHeaderTradeAgreement>
              <SellerTradeParty><Name>Seller GmbH</Name><SpecifiedTaxRegistration><ID schemeID="VA">DE123456789</ID></SpecifiedTaxRegistration></SellerTradeParty>
              <BuyerTradeParty><Name>Buyer &amp; Sons</Name></BuyerTradeParty>
            </ApplicableHeaderTradeAgreement>
            <ApplicableHeaderTradeSettlement><InvoiceCurrencyCode>EUR</InvoiceCurrencyCode>
              <SpecifiedTradeAllowanceCharge><ChargeIndicator><t:Indicator>false</t:Indicator></ChargeIndicator><ActualAmount>10.0</ActualAmount><Reason>Discount</Reason>
                <CategoryTradeTax><TypeCode>VAT</TypeCode><CategoryCode>S</CategoryCode><RateApplicablePercent>19</RateApplicablePercent></CategoryTradeTax></SpecifiedTradeAllowanceCharge>
            </ApplicableHeaderTradeSettlement>
          </r:SupplyChainTradeTransaction>
        </r:CrossIndustryInvoice>
        """;

    private string Save(string text, string name = "invoice.xml")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private async Task<string> TextAsync(string xml, string target) =>
        await File.ReadAllTextAsync(await ConvertAsync(Save(xml), target), TestContext.Current.CancellationToken);

    /// <summary>The text of the page, one paragraph or cell per line.</summary>
    private async Task<string> PageAsync(string xml) => (await TextAsync(xml, "txt")).ReplaceLineEndings("\n");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_spellings_become_the_same_table_with_the_amounts_of_the_file(bool cii)
    {
        var lines = (await TextAsync(cii ? CiiInvoice : UblInvoice(), "csv")).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        const string Head = "R-42,Invoice,2026-06-27,Seller GmbH,DE123456789,Buyer & Sons,";
        Assert.Equal(
        [
            "Invoice,Type,Issue date,Seller,Seller VAT ID,Buyer,Line,Item number,Item,Quantity,Unit,Net price,Price per,VAT %,VAT category,Net amount,Currency",
            Head + "1,007,Office chair,10,pcs,218.05,,19,S,2180.5,EUR",
            Head + "2,,\"Screws, M4\",250,pcs,12.000,100,0,AE,30,EUR",
            Head + ",,Discount,,,,,19,S,-10.0,EUR",
        ], lines);
    }

    [Fact]
    public async Task The_page_shows_lines_and_totals_as_they_are_even_when_they_do_not_add_up()
    {
        var page = await PageAsync(UblInvoice(total: "9999.99"));

        Assert.Contains("Invoice R-42\n", page);
        Assert.Contains("Buyer & Sons\n", page);
        Assert.Contains("10 pcs\n218.05\n19\n2180.5\n", page);
        Assert.Contains("250 pcs\n12.000 / 100\n0 (reverse charge)\n30\n", page);
        Assert.Contains("Total without VAT\n9999.99\nVAT\n412.4\nVAT in SEK\n4536.4\nAmount due\n2612.9", page);
        Assert.DoesNotContain("Other values", page);
    }

    [Fact]
    public async Task Values_without_a_place_are_listed_and_a_signature_is_only_mentioned()
    {
        var page = await PageAsync(UblInvoice(UblLines.Replace("<b:Name>Screws, M4</b:Name>", "<b:Name>Screws, M4</b:Name><a:OriginCountry><b:Name>Norway</b:Name></a:OriginCountry>"), extra: """
            <a:AdditionalDocumentReference><b:ID>A-1</b:ID><a:Attachment><b:EmbeddedDocumentBinaryObject filename="hours.pdf">JVBERi0x</b:EmbeddedDocumentBinaryObject></a:Attachment></a:AdditionalDocumentReference>
            <a:Signature><b:ID>signed-by</b:ID></a:Signature>
            """));

        Assert.Contains("AdditionalDocumentReference / ID\nA-1\n", page);
        Assert.Contains("AdditionalDocumentReference / Attachment / EmbeddedDocumentBinaryObject\nhours.pdf", page);
        Assert.Contains("InvoiceLine 2 / Item / OriginCountry / Name\nNorway", page);
        Assert.Contains("Signature\nin the file, not checked\n", page);
        Assert.DoesNotContain("JVBERi0x", page);
        Assert.DoesNotContain("signed-by", page);
    }

    [Fact]
    public async Task An_invoice_without_lines_gives_its_total_as_the_only_row()
    {
        var lines = (await TextAsync(UblInvoice(lines: ""), "csv")).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.EndsWith(",Total without VAT,,,,,,,2200.5,EUR", lines[1]);
    }

    [Fact]
    public async Task A_credit_note_is_named_as_one()
    {
        var page = await PageAsync(UblInvoice().Replace("Invoice-2", "CreditNote-2").Replace("u:Invoice", "u:CreditNote")
            .Replace("<b:InvoiceTypeCode>380</b:InvoiceTypeCode>", "").Replace("InvoiceLine", "CreditNoteLine").Replace("InvoicedQuantity", "CreditedQuantity"));

        Assert.StartsWith("Credit note R-42\n", page.TrimStart('\uFEFF'));
        Assert.Contains("10 pcs\n218.05\n", page);
    }

    [Fact]
    public async Task An_invoice_as_data_and_other_xml_convert_as_before()
    {
        var invoice = Save(UblInvoice());
        Assert.Equal(JsonData.Write(XmlData.Read(invoice)), await File.ReadAllTextAsync(await ConvertAsync(invoice, "json"), TestContext.Current.CancellationToken));

        // The name alone makes no invoice, and other UBL documents are none.
        Assert.Equal("ID\r\n1\r\n2\r\n", (await TextAsync("<Invoice><row><ID>1</ID></row><row><ID>2</ID></row></Invoice>", "csv")).TrimStart('\uFEFF'));
        Assert.Equal("@xmlns,ID\r\n" + Ubl + "Order-2,1\r\n", (await TextAsync($"<Order xmlns=\"{Ubl}Order-2\"><ID>1</ID></Order>", "csv")).TrimStart('\uFEFF'));
        Assert.All(["docx", "hwpx", "txt", "html", "xlsx"], to => Assert.Equal("csv", fx.Catalog.CreatePlanner().Plan("xml", to)!.Steps[0].To));
    }

    [Fact]
    public async Task A_dtd_is_refused_and_its_external_entity_is_not_read()
    {
        var secret = Save("top secret", "secret.txt");
        var input = Save(UblInvoice(seller: "&x;").Replace("<u:Invoice ", $"<!DOCTYPE u:Invoice [<!ENTITY x SYSTEM \"{new Uri(secret)}\">]>\n<u:Invoice "));

        foreach (var target in new[] { "csv", "docx" })
        {
            var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
            Assert.Equal(JobState.Failed, job.State);
            Assert.Contains("DTD", Assert.Single(job.Files).ErrorDetail);
            Assert.Empty(job.Outputs);
        }
    }

    [Fact]
    public async Task Size_depth_elements_and_lines_have_limits()
    {
        await AssertTooLargeAsync("nested over 1000 levels", UblInvoice(extra:
            string.Concat(Enumerable.Repeat("<b:Note>", 1000)) + string.Concat(Enumerable.Repeat("</b:Note>", 1000))));
        await AssertTooLargeAsync("over 1000000 XML elements", UblInvoice(extra: string.Concat(Enumerable.Repeat("<b:Note/>", 1_000_000))));
        await AssertTooLargeAsync("over 20000 invoice lines", UblInvoice(lines: string.Concat(Enumerable.Repeat("<a:InvoiceLine/>", 20_001))));
        await AssertTooLargeAsync("over 256 MB", UblInvoice(), BoundedXml.MaxPartBytes + 1);

        async Task AssertTooLargeAsync(string detail, string xml, long size = 0)
        {
            var input = Save(xml);
            if (size > 0)
                using (var file = File.OpenWrite(input))
                    file.SetLength(size); // sparse: nothing is written
            var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "csv" });
            var refused = Assert.Single(job.Files);
            Assert.Equal("error.document_too_large", refused.ErrorKey);
            Assert.Contains(detail, refused.ErrorDetail);
            Assert.Empty(job.Outputs);
        }
    }

    [Fact]
    public void Only_an_invoice_is_scanned_for_text_that_needs_shaping()
    {
        Assert.Equal("Arabic", ComplexScripts.FindInFile(Save(UblInvoice(seller: "شركة البائع")), "xml"));
        Assert.Null(ComplexScripts.FindInFile(Save("<rows><row><a>شركة البائع</a></row></rows>"), "xml"));
    }
}
