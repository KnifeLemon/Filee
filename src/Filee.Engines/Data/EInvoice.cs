// Electronic invoices as XML (EN 16931: XRechnung, Peppol BIS) → a page to read and a table of their lines (#2555). Public
// bodies and companies in the EU send the XML alone, and it is no table and no text: as plain data it reaches neither Word
// nor Excel. Two spellings of the same invoice are read, told by the name and namespace of the root element: UBL 2.x
// (Invoice, CreditNote) and UN/CEFACT CII (CrossIndustryInvoice). Every other XML stays data (XmlData).
// - The values are the invoice's own: nothing is calculated, corrected or checked, and amounts are written as the file has
//   them. Only an allowance, which the file marks as taken off, gets a minus sign.
// - A value without a place on the page is listed at its end under the name it has in the file. Files embedded in the
//   invoice are named, not opened; a signature is mentioned, not checked.
// - The page's words are English, as an e-mail's headers are (EmlConverter). It is a copy to read: the XML is the invoice.
// - Invoices come from strangers: a DTD is refused, and the size, the depth, the elements and the lines have limits.

using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Data;

/// <summary>Reads UBL and CII invoices.</summary>
internal sealed class EInvoice
{
    private const string UblNamespace = "urn:oasis:names:specification:ubl:schema:xsd:";

    /// <summary>Lines of one invoice read; the largest ones (telephone bills) have some thousands.</summary>
    private const int MaxLines = 20_000;

    /// <summary>XML elements of one invoice read, some 25 a line.</summary>
    private const int MaxElements = 1_000_000;

    /// <summary>Values without a place on the page that are listed; the rest is counted.</summary>
    private const int MaxOtherValues = 1000;

    private static readonly XName UblInvoice = XName.Get("Invoice", UblNamespace + "Invoice-2");
    private static readonly XName UblCreditNote = XName.Get("CreditNote", UblNamespace + "CreditNote-2");
    private static readonly XName Cii = XName.Get("CrossIndustryInvoice", "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100");

    private static readonly string[] Columns =
        ["Invoice", "Type", "Issue date", "Seller", "Seller VAT ID", "Buyer", "Line", "Item number", "Item", "Quantity", "Unit",
         "Net price", "Price per", "VAT %", "VAT category", "Net amount", "Currency"];

    private readonly XElement _root;
    private readonly bool _ubl;
    private readonly HashSet<XElement> _read = [];

    private EInvoice(XElement root)
    {
        _root = root;
        _ubl = root.Name != Cii;
    }

    /// <summary>True when the root element of an XML file is that of an invoice read here. Reads no further than that.</summary>
    public static bool IsInvoice(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = DeclaredEncoding.CreateXmlReader(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            return reader.MoveToContent() == XmlNodeType.Element && IsInvoice(XName.Get(reader.LocalName, reader.NamespaceURI));
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return false; // reading it as data says what is wrong with it
        }
    }

    private static bool IsInvoice(XName root) => root == UblInvoice || root == UblCreditNote || root == Cii;

    /// <summary>Reads an invoice.</summary>
    /// <exception cref="ConversionRefusedException">The file is over a limit (<see cref="BoundedXml"/> has those on size and depth).</exception>
    public static EInvoice Load(string path)
    {
        XDocument xml;
        try
        {
            xml = BoundedXml.File(path, LoadOptions.None, DtdProcessing.Prohibit, MaxElements);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"Not a valid invoice: {ex.Message}", ex);
        }
        if (xml.Root is not { } root || !IsInvoice(root.Name))
            throw new InvalidDataException("The XML is no UBL or CII invoice.");
        var invoice = new EInvoice(root);
        if (invoice.LineElements().Count > MaxLines)
            throw new ConversionRefusedException("error.document_too_large", $"{Path.GetFileName(path)}: over {MaxLines} invoice lines");
        return invoice;
    }

    /// <summary>An invoice as its page in the document model.</summary>
    public static HDocument ReadDocument(string path, string mediaFolder) =>
        HtmlReader.ToDocument(HtmlReader.Parse(Load(path).Page(), new HtmlReadOptions { BaseFolder = mediaFolder, MediaFolder = mediaFolder }));

    // ───────────────────────── Finding values ─────────────────────────

    /// <summary>
    /// The elements at a path of local names below <paramref name="at"/>, in the spelling of this file. "A/B|C" also
    /// looks at C where A/B has none.
    /// </summary>
    private List<XElement> All(XElement? at, string ubl, string cii)
    {
        foreach (var path in (_ubl ? ubl : cii).Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            IEnumerable<XElement> found = at is null ? [] : [at];
            foreach (var name in path.Split('/'))
                found = found.Elements().Where(e => e.Name.LocalName == name);
            if (found.ToList() is { Count: > 0 } elements)
                return elements;
        }
        return [];
    }

    private XElement? One(XElement? at, string ubl, string cii) => All(at, ubl, cii).FirstOrDefault();

    private string Text(XElement? at, string ubl, string cii) => Read(One(at, ubl, cii));

    /// <summary>Every value at a path, one after the other.</summary>
    private string Texts(XElement? at, string ubl, string cii, string separator = ", ") =>
        Join(separator, [.. All(at, ubl, cii).Select(Read)]);

    /// <summary>The text of an element, which then counts as shown.</summary>
    private string Read(XElement? element)
    {
        if (element is null)
            return "";
        _read.Add(element);
        return element.HasElements ? "" : element.Value.Trim();
    }

    private static string Join(string separator, params string[] parts) => string.Join(separator, parts.Where(p => p.Length > 0));

    /// <summary>"20260627" (CII's format 102) and "2026-06-27" → "2026-06-27"; anything else as it is.</summary>
    private static string Date(string text) =>
        DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : text;

    // ───────────────────────── The parts of an invoice ─────────────────────────

    private const string Agreement = "SupplyChainTradeTransaction/ApplicableHeaderTradeAgreement/";
    private const string Delivery = "SupplyChainTradeTransaction/ApplicableHeaderTradeDelivery/";
    private const string Settlement = "SupplyChainTradeTransaction/ApplicableHeaderTradeSettlement/";
    private const string Sums = Settlement + "SpecifiedTradeSettlementHeaderMonetarySummation/";

    private string Number => Text(_root, "ID", "ExchangedDocument/ID");
    private string IssueDate => Date(Text(_root, "IssueDate", "ExchangedDocument/IssueDateTime/DateTimeString"));
    private string Currency => Text(_root, "DocumentCurrencyCode", Settlement + "InvoiceCurrencyCode");
    private XElement? Seller => One(_root, "AccountingSupplierParty/Party", Agreement + "SellerTradeParty");
    private XElement? Buyer => One(_root, "AccountingCustomerParty/Party", Agreement + "BuyerTradeParty");

    /// <summary>The kind of invoice by its code (UNTDID 1001, the ones EN 16931 invoices use).</summary>
    private string Kind => Text(_root, "InvoiceTypeCode|CreditNoteTypeCode", "ExchangedDocument/TypeCode") switch
    {
        "" when _root.Name == UblCreditNote => "Credit note",
        "" or "380" => "Invoice",
        "81" or "83" or "261" or "381" or "396" or "532" => "Credit note",
        "383" => "Debit note",
        "384" => "Corrected invoice",
        "326" or "875" or "876" => "Partial invoice",
        "877" => "Final invoice",
        "386" => "Prepayment invoice",
        "389" => "Self-billed invoice",
        var code => $"{(_root.Name == UblCreditNote ? "Credit note" : "Invoice")} (type {code})",
    };

    private string Name(XElement? party) =>
        Text(party, "PartyLegalEntity/RegistrationName|PartyName/Name", "Name|SpecifiedLegalOrganization/TradingBusinessName");

    /// <summary>A party's VAT number, or with <paramref name="vat"/> false its other tax number.</summary>
    private string TaxNumber(XElement? party, bool vat) => Join(", ", [.. _ubl
        ? All(party, "PartyTaxScheme", "").Where(s => vat == (Text(s, "TaxScheme/ID", "") == "VAT")).Select(s => Text(s, "CompanyID", ""))
        : All(party, "", "SpecifiedTaxRegistration/ID").Where(id => vat == ((string?)id.Attribute("schemeID") == "VA")).Select(Read)]);

    private List<string> Party(XElement? party)
    {
        var name = Name(party);
        var trade = Text(party, "PartyName/Name", "SpecifiedLegalOrganization/TradingBusinessName");
        List<string> lines = [name, trade == name ? "" : trade, .. Address(One(party, "PostalAddress", "PostalTradeAddress"))];
        lines.Add(Labelled("VAT ID", TaxNumber(party, vat: true)));
        lines.Add(Labelled("Tax number", TaxNumber(party, vat: false)));
        lines.Add(Labelled("Registration", Text(party, "PartyLegalEntity/CompanyID", "SpecifiedLegalOrganization/ID")));
        lines.Add(Labelled("ID", Texts(party, "PartyIdentification/ID", "ID|GlobalID")));
        lines.Add(Text(party, "PartyLegalEntity/CompanyLegalForm", "Description"));
        lines.Add(Labelled("Contact", Join(", ", Text(party, "Contact/Name", "DefinedTradeContact/PersonName"),
            Text(party, "", "DefinedTradeContact/DepartmentName"),
            Text(party, "Contact/Telephone", "DefinedTradeContact/TelephoneUniversalCommunication/CompleteNumber"),
            Text(party, "Contact/ElectronicMail", "DefinedTradeContact/EmailURIUniversalCommunication/URIID"))));
        lines.Add(Labelled("Electronic address", Text(party, "EndpointID", "URIUniversalCommunication/URIID")));
        return lines.Where(l => l.Length > 0).ToList();
    }

    private List<string> Address(XElement? address) =>
    [
        Text(address, "StreetName", "LineOne"), Text(address, "AdditionalStreetName", "LineTwo"), Text(address, "AddressLine/Line", "LineThree"),
        Join(" ", Text(address, "PostalZone", "PostcodeCode"), Text(address, "CityName", "CityName")),
        Join(", ", Text(address, "CountrySubentity", "CountrySubDivisionName"), Text(address, "Country/IdentificationCode", "CountryID")),
    ];

    private static string Labelled(string label, string value) => value.Length == 0 ? "" : $"{label}: {value}";

    private string Period(XElement? at, string ubl, string cii)
    {
        var period = One(at, ubl, cii);
        return Join(" – ", Date(Text(period, "StartDate", "StartDateTime/DateTimeString")), Date(Text(period, "EndDate", "EndDateTime/DateTimeString")));
    }

    /// <summary>One row of the items: a line of the invoice, or an allowance or charge on all of it (no number).</summary>
    private sealed record Line(string Id, string ItemNumber, string Item, List<string> Details, string Quantity, string Unit, string Price, string Per, string Vat,
        string Category, string Amount);

    private List<XElement> LineElements() =>
        All(_root, "InvoiceLine|CreditNoteLine", "SupplyChainTradeTransaction/IncludedSupplyChainTradeLineItem");

    private List<Line> Lines()
    {
        var lines = new List<Line>();
        foreach (var line in LineElements())
        {
            const string trade = "SpecifiedLineTradeAgreement/", settled = "SpecifiedLineTradeSettlement/";
            var quantity = One(line, "InvoicedQuantity|CreditedQuantity", "SpecifiedLineTradeDelivery/BilledQuantity");
            var per = Text(line, "Price/BaseQuantity", trade + "NetPriceProductTradePrice/BasisQuantity");
            var tax = One(line, "Item/ClassifiedTaxCategory", settled + "ApplicableTradeTax");
            List<string> details =
            [
                Text(line, "Item/Description", "SpecifiedTradeProduct/Description"),
                .. All(line, "Item/AdditionalItemProperty", "SpecifiedTradeProduct/ApplicableProductCharacteristic")
                    .Select(p => Labelled(Text(p, "Name", "Description"), Text(p, "Value", "Value"))),
                Labelled("Buyer's item number", Text(line, "Item/BuyersItemIdentification/ID", "SpecifiedTradeProduct/BuyerAssignedID")),
                Labelled("Order line", Text(line, "OrderLineReference/LineID", trade + "BuyerOrderReferencedDocument/LineID")),
                Labelled("Period", Period(line, "InvoicePeriod", settled + "BillingSpecifiedPeriod")),
                .. All(line, "AllowanceCharge", settled + "SpecifiedTradeAllowanceCharge").Select(a => Join(" ", Reason(a), Signed(a))),
                Texts(line, "Note", "AssociatedDocumentLineDocument/IncludedNote/Content", "\n"),
            ];
            lines.Add(new Line(Text(line, "ID", "AssociatedDocumentLineDocument/LineID"),
                Text(line, "Item/SellersItemIdentification/ID|Item/StandardItemIdentification/ID", "SpecifiedTradeProduct/SellerAssignedID|SpecifiedTradeProduct/GlobalID"),
                Text(line, "Item/Name", "SpecifiedTradeProduct/Name"), details.Where(d => d.Length > 0).ToList(),
                Read(quantity), Unit((string?)quantity?.Attribute("unitCode") ?? ""),
                Text(line, "Price/PriceAmount", trade + "NetPriceProductTradePrice/ChargeAmount"), per is "1" or "1.0" or "1.00" ? "" : per, Rate(tax), Category(tax),
                Text(line, "LineExtensionAmount", settled + "SpecifiedTradeSettlementLineMonetarySummation/LineTotalAmount")));
        }
        if (lines.Count == 0)
            return lines;
        foreach (var on in All(_root, "AllowanceCharge", Settlement + "SpecifiedTradeAllowanceCharge"))
        {
            var tax = One(on, "TaxCategory", "CategoryTradeTax");
            lines.Add(new Line("", "", Reason(on), [], "", "", "", "", Rate(tax), Category(tax), Signed(on)));
        }
        return lines;
    }

    private bool IsCharge(XElement of) => Text(of, "ChargeIndicator", "ChargeIndicator/Indicator") is "true" or "1";

    private string Reason(XElement of)
    {
        var reason = Text(of, "AllowanceChargeReason", "Reason");
        if (reason.Length == 0)
            reason = Join(" ", IsCharge(of) ? "Charge" : "Allowance", Text(of, "AllowanceChargeReasonCode", "ReasonCode"));
        var percent = Text(of, "MultiplierFactorNumeric", "CalculationPercent");
        return Join(" ", reason, percent.Length > 0 ? $"({percent} %)" : "");
    }

    /// <summary>The amount of an allowance (taken off) or a charge (added), as it counts.</summary>
    private string Signed(XElement of)
    {
        var amount = Text(of, "Amount", "ActualAmount");
        return IsCharge(of) || amount.Length == 0 ? amount : amount.StartsWith('-') ? amount[1..] : "-" + amount;
    }

    private string Rate(XElement? tax) => Text(tax, "Percent", "RateApplicablePercent");

    /// <summary>The code of a VAT category (UNTDID 5305): "S" is the standard rate.</summary>
    private string Category(XElement? tax) => Text(tax, "ID", "CategoryCode");

    /// <summary>A VAT rate as the page shows it: "19", or with what its category says ("0 (reverse charge)").</summary>
    private static string Vat(string rate, string category)
    {
        var words = category switch
        {
            "AE" => "reverse charge",
            "E" => "exempt",
            "G" => "export",
            "K" => "intra-community",
            "O" => "not subject to VAT",
            _ => "",
        };
        return words.Length == 0 || rate.Length == 0 ? rate + words : $"{rate} ({words})";
    }

    /// <summary>The everyday units of UN/ECE Recommendation 20 as people write them; the others keep their code.</summary>
    private static string Unit(string code) => code switch
    {
        "C62" or "H87" or "EA" or "XPP" or "NAR" => "pcs",
        "HUR" => "h",
        "MIN" => "min",
        "DAY" => "days",
        "MON" => "months",
        "ANN" => "years",
        "KGM" => "kg",
        "GRM" => "g",
        "TNE" => "t",
        "MTR" => "m",
        "KMT" => "km",
        "MTK" => "m²",
        "MTQ" => "m³",
        "LTR" => "l",
        "KWH" => "kWh",
        "LS" => "lump sum",
        "P1" => "%",
        _ => code,
    };

    // ───────────────────────── Table and page ─────────────────────────

    /// <summary>
    /// The items under a header row, each with its invoice's number, date and parties, so the tables of several
    /// invoices can be put together. Allowances and charges on the whole invoice are rows too: the net amounts add up to
    /// the invoice's total without VAT, if its own numbers do. An invoice without lines gives that total as its one row.
    /// </summary>
    public List<List<string>> Table()
    {
        string[] of = [Number, Kind, IssueDate, Name(Seller), TaxNumber(Seller, vat: true), Name(Buyer)];
        var currency = Currency;
        var lines = Lines();
        if (lines.Count == 0)
            lines.Add(new Line("", "", "Total without VAT", [], "", "", "", "", "", "", Text(_root, "LegalMonetaryTotal/TaxExclusiveAmount", Sums + "TaxBasisTotalAmount")));
        return
        [
            [.. Columns],
            .. lines.Select(l => (List<string>)[.. of, l.Id, l.ItemNumber, l.Item, l.Quantity, l.Unit, l.Price, l.Per, l.Vat, l.Category, l.Amount, currency]),
        ];
    }

    /// <summary>The invoice as an HTML page.</summary>
    public string Page()
    {
        var page = new StringBuilder();
        var title = Join(" ", Kind, Number);
        page.Append($"<html><head><title>{Html(title)}</title></head><body><h1>{Html(title)}</h1>");

        Grid(page, ["Seller", "Buyer"], [[string.Join('\n', Party(Seller)), string.Join('\n', Party(Buyer))]], right: 2, [50, 50]);

        var shipTo = One(_root, "Delivery", Delivery + "ShipToTradeParty");
        Pairs(page, "Details",
            ("Issue date", IssueDate),
            ("Due date", Date(Text(_root, "DueDate|PaymentMeans/PaymentDueDate", Settlement + "SpecifiedTradePaymentTerms/DueDateDateTime/DateTimeString"))),
            ("Delivery date", Date(Text(_root, "Delivery/ActualDeliveryDate", Delivery + "ActualDeliverySupplyChainEvent/OccurrenceDateTime/DateTimeString"))),
            ("Billing period", Period(_root, "InvoicePeriod", Settlement + "BillingSpecifiedPeriod")),
            ("Buyer reference", Text(_root, "BuyerReference", Agreement + "BuyerReference")),
            ("Order", Text(_root, "OrderReference/ID", Agreement + "BuyerOrderReferencedDocument/IssuerAssignedID")),
            ("Sales order", Text(_root, "OrderReference/SalesOrderID", Agreement + "SellerOrderReferencedDocument/IssuerAssignedID")),
            ("Contract", Text(_root, "ContractDocumentReference/ID", Agreement + "ContractReferencedDocument/IssuerAssignedID")),
            ("Project", Text(_root, "ProjectReference/ID", Agreement + "SpecifiedProcuringProject/ID")),
            ("Earlier invoice", Texts(_root, "BillingReference/InvoiceDocumentReference/ID", Settlement + "InvoiceReferencedDocument/IssuerAssignedID")),
            ("Deliver to", Join(", ", [Text(shipTo, "DeliveryParty/PartyName/Name", "Name"), .. Address(One(shipTo, "DeliveryLocation/Address", "PostalTradeAddress"))])),
            ("Currency", Currency),
            ("Signature", Values().Any(e => e.Name.LocalName == "Signature") ? "in the file, not checked" : ""));

        if (Lines() is { Count: > 0 } lines)
        {
            page.Append("<h2>Items</h2>");
            Grid(page, ["Line", "Item", "Quantity", "Net price", "VAT %", "Net amount"], lines.Select(l => (string[])
            [
                l.Id, string.Join('\n', l.Details.Prepend(Join(" ", l.Item, l.ItemNumber.Length > 0 ? $"({l.ItemNumber})" : ""))),
                Join(" ", l.Quantity, l.Unit), Join(" / ", l.Price, l.Per), Vat(l.Vat, l.Category), l.Amount,
            ]), right: 2, [8, 42, 12, 13, 11, 14]);
        }

        var taxes = All(_root, "TaxTotal/TaxSubtotal", Settlement + "ApplicableTradeTax").Select(tax => (string[])
        [
            Join(" – ", Vat(Rate(One(tax, "TaxCategory", "") ?? tax), Category(One(tax, "TaxCategory", "") ?? tax)), Text(tax, "TaxCategory/TaxExemptionReason|TaxCategory/TaxExemptionReasonCode", "ExemptionReason|ExemptionReasonCode")),
            Text(tax, "TaxableAmount", "BasisAmount"), Text(tax, "TaxAmount", "CalculatedAmount"),
        ]).ToList();
        if (taxes.Count > 0)
        {
            page.Append("<h2>VAT</h2>");
            Grid(page, ["VAT %", "Net amount", "VAT amount"], taxes, right: 1, [50, 25, 25]);
        }

        Pairs(page, $"Total{(Currency.Length > 0 ? $" in {Currency}" : "")}",
        [
            ("Sum of the lines", Text(_root, "LegalMonetaryTotal/LineExtensionAmount", Sums + "LineTotalAmount")),
            ("Allowances", Text(_root, "LegalMonetaryTotal/AllowanceTotalAmount", Sums + "AllowanceTotalAmount")),
            ("Charges", Text(_root, "LegalMonetaryTotal/ChargeTotalAmount", Sums + "ChargeTotalAmount")),
            ("Total without VAT", Text(_root, "LegalMonetaryTotal/TaxExclusiveAmount", Sums + "TaxBasisTotalAmount")),
            .. All(_root, "TaxTotal/TaxAmount", Sums + "TaxTotalAmount").Select(VatTotal),
            ("Total with VAT", Text(_root, "LegalMonetaryTotal/TaxInclusiveAmount", Sums + "GrandTotalAmount")),
            ("Already paid", Text(_root, "LegalMonetaryTotal/PrepaidAmount", Sums + "TotalPrepaidAmount")),
            ("Rounding", Text(_root, "LegalMonetaryTotal/PayableRoundingAmount", Sums + "RoundingAmount")),
            ("Amount due", Text(_root, "LegalMonetaryTotal/PayableAmount", Sums + "DuePayableAmount")),
        ]);

        const string means = Settlement + "SpecifiedTradeSettlementPaymentMeans/";
        Pairs(page, "Payment",
            ("Means (code)", Texts(_root, "PaymentMeans/PaymentMeansCode", means + "TypeCode")),
            ("Terms", Texts(_root, "PaymentTerms/Note", Settlement + "SpecifiedTradePaymentTerms/Description", "\n")),
            ("Account (IBAN)", Texts(_root, "PaymentMeans/PayeeFinancialAccount/ID",
                means + "PayeePartyCreditorFinancialAccount/IBANID|" + means + "PayeePartyCreditorFinancialAccount/ProprietaryID", "\n")),
            ("Account holder", Texts(_root, "PaymentMeans/PayeeFinancialAccount/Name", means + "PayeePartyCreditorFinancialAccount/AccountName", "\n")),
            ("Bank (BIC)", Texts(_root, "PaymentMeans/PayeeFinancialAccount/FinancialInstitutionBranch/ID", means + "PayeeSpecifiedCreditorFinancialInstitution/BICID", "\n")),
            ("Payment reference", Texts(_root, "PaymentMeans/PaymentID", Settlement + "PaymentReference")),
            ("Payee", Text(_root, "PayeeParty/PartyName/Name", Settlement + "PayeeTradeParty/Name")),
            ("Debited account", Text(_root, "PaymentMeans/PaymentMandate/PayerFinancialAccount/ID", means + "PayerPartyDebtorFinancialAccount/IBANID")),
            ("Mandate", Text(_root, "PaymentMeans/PaymentMandate/ID", Settlement + "SpecifiedTradePaymentTerms/DirectDebitMandateID")));

        Pairs(page, "Notes", [.. All(_root, "Note", "ExchangedDocument/IncludedNote/Content").Select(n => ("", Read(n)))]);
        Pairs(page, "Other values in the file", [.. OtherValues()]);
        return page.Append("</body></html>").ToString();
    }

    /// <summary>The VAT of the whole invoice, which the file can repeat in the currency of the tax office.</summary>
    private (string, string) VatTotal(XElement amount) =>
        ((string?)amount.Attribute("currencyID") is { Length: > 0 } other && other != Currency ? $"VAT in {other}" : "VAT", Read(amount));

    /// <summary>The values no part of the page took, by their own names ("InvoiceLine 2 / Item / OriginCountry / Name").</summary>
    private IEnumerable<(string, string)> OtherValues()
    {
        var others = Values().Where(e => !_read.Contains(e) && e.Name.LocalName != "Signature" && !Codes.Contains(e.Name.LocalName)
            && e.Parent?.Parent?.Name.LocalName != "ExchangedDocumentContext" && ValueOf(e) is not ("" or "VAT")).ToList(); // "VAT": the kind of every tax
        foreach (var other in others.Take(MaxOtherValues))
            yield return (string.Join(" / ", other.AncestorsAndSelf().Reverse().Skip(1).Select(NameOf)), ValueOf(other));
        if (others.Count > MaxOtherValues)
            yield return ("…", $"{others.Count - MaxOtherValues} more values, in the XML only");
    }

    private string NameOf(XElement element) => element.Name.LocalName is "InvoiceLine" or "CreditNoteLine" or "IncludedSupplyChainTradeLineItem"
        ? Join(" ", element.Name.LocalName, Text(element, "ID", "AssociatedDocumentLineDocument/LineID")) : element.Name.LocalName;

    private static string ValueOf(XElement element) => element.Name.LocalName is "EmbeddedDocumentBinaryObject" or "AttachmentBinaryObject"
        ? (string?)element.Attribute("filename") ?? "a file" : element.Value.Trim();

    /// <summary>The elements without children in reading order; a signature is one, whatever it holds.</summary>
    private IEnumerable<XElement> Values()
    {
        var open = new Stack<XElement>([_root]);
        while (open.TryPop(out var element))
        {
            if (!element.HasElements || element.Name.LocalName == "Signature")
                yield return element;
            else
                foreach (var child in element.Elements().Reverse())
                    open.Push(child);
        }
    }

    /// <summary>Codes that say how the file is written, or repeat what the page says in words next to them.</summary>
    private static readonly HashSet<string> Codes =
        ["CustomizationID", "ProfileID", "UBLVersionID", "SubjectCode", "AllowanceChargeReasonCode", "ReasonCode", "TaxExemptionReasonCode", "ExemptionReasonCode"];

    private static void Pairs(StringBuilder page, string heading, params (string Label, string Value)[] pairs)
    {
        var shown = pairs.Where(p => p.Value.Length > 0).ToList();
        if (shown.Count == 0)
            return;
        page.Append($"<h2>{Html(heading)}</h2>");
        if (shown.All(p => p.Label.Length == 0))
            page.Append(string.Concat(shown.Select(p => $"<p>{Html(p.Value)}</p>")));
        else
            Grid(page, null, shown.Select(p => (string[])[p.Label, p.Value]), right: 2, [35, 65]);
    }

    /// <summary>A table with columns as wide as <paramref name="widths"/> (%); those from <paramref name="right"/> on hold numbers and are set to the right.</summary>
    private static void Grid(StringBuilder page, string[]? header, IEnumerable<string[]> rows, int right, int[] widths)
    {
        page.Append($"<table border=\"1\" width=\"100%\"><colgroup>{string.Concat(widths.Select(w => $"<col width=\"{w}%\">"))}</colgroup>");
        if (header is not null)
            page.Append($"<thead><tr>{string.Concat(header.Select((h, i) => Cell("th", h, i)))}</tr></thead>");
        foreach (var row in rows)
            page.Append($"<tr>{string.Concat(row.Select((c, i) => Cell("td", c, i)))}</tr>");
        page.Append("</table>");

        string Cell(string tag, string text, int column) => $"<{tag} style=\"text-align:{(column >= right ? "right" : "left")}\">{Html(text)}</{tag}>";
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text).ReplaceLineEndings("<br/>");
}
