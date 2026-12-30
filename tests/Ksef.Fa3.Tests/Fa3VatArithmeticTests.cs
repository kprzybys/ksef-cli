using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Schema;

namespace Ksef.Fa3.Tests;

public partial class Fa3VatArithmeticTests
{
    private static string ValidXml => TestInvoices.Fill("invoice-template-fa-3.xml");

    [Fact]
    public void CorrectInvoice_HasNoVatErrors()
    {
        Assert.Empty(Fa3VatArithmetic.Check(Utf8(ValidXml)));
        Assert.Empty(Fa3Validator.Validate(Utf8(ValidXml)));
    }

    [Fact]
    public void WrongP14_IsReportedWithPosition()
    {
        string xml = ValidXml.Replace("<P_14_1>10.03</P_14_1>", "<P_14_1>11.03</P_14_1>", StringComparison.Ordinal);

        Fa3ValidationError error = Assert.Single(Fa3Validator.Validate(Utf8(xml)));

        Assert.Contains("P_14_1 = 11.03", error.Message);
        Assert.True(error.Line > 1);
        Assert.Equal(XmlSeverityType.Warning, error.Severity);
        Assert.False(error.IsBlocking);
    }

    [Fact]
    public void P14_OffByOneGrosz_IsTolerated()
    {
        string xml = ValidXml.Replace("<P_14_1>10.03</P_14_1>", "<P_14_1>10.04</P_14_1>", StringComparison.Ordinal);

        Assert.Empty(Fa3VatArithmetic.Check(Utf8(xml)));
    }

    [Fact]
    public void WrongP13_IsReported()
    {
        string xml = ValidXml.Replace("<P_13_1>43.60</P_13_1>", "<P_13_1>50.00</P_13_1>", StringComparison.Ordinal);

        Assert.Contains(Fa3VatArithmetic.Check(Utf8(xml)), e => e.Message.Contains("P_13_1 = 50.00"));
    }

    [Fact]
    public void NonVatInvoiceKinds_AreSkipped()
    {
        string xml = ValidXml.Replace("<P_14_1>10.03</P_14_1>", "<P_14_1>99.00</P_14_1>", StringComparison.Ordinal)
            .Replace("<RodzajFaktury>VAT</RodzajFaktury>", "<RodzajFaktury>ZAL</RodzajFaktury>", StringComparison.Ordinal);

        Assert.Empty(Fa3VatArithmetic.Check(Utf8(xml)));
    }

    [Fact]
    public void MfSamples_HaveNoFalseAlarms()
    {
        foreach (string template in new[] { "invoice-template-fa-3-with-custom-Subject3.xml", "invoice-template-fa-3-with-attachment.xml", "invoice-template-fa-3-with-custom-Subject2.xml" })
        {
            Assert.Empty(Fa3VatArithmetic.Check(Utf8(TestInvoices.Fill(template))));
        }
    }

    [Fact]
    public void TaxSummedFromRows_WithoutP11Vat_IsNotBlocking()
    {
        // 10 × 19,90: podatek od wiersza 4,58 × 10 = 45,80, od sumy 45,77 — obie metody są poprawne.
        string xml = WithRows(10, "<P_9A>19.90</P_9A><P_11>19.90</P_11>", 199.00m, 45.80m);

        Assert.DoesNotContain(Fa3Validator.Validate(Utf8(xml)), e => e.IsBlocking);
    }

    [Fact]
    public void TaxFromGross_WithNetAndGrossRows_IsNotBlocking()
    {
        // 10 × 9,99 brutto: podatek od sumy brutto 18,68, netto 81,22; suma zaokrąglonych P_11 to 81,20.
        string xml = WithRows(10, "<P_9B>9.99</P_9B><P_11>8.12</P_11><P_11A>9.99</P_11A>", 81.22m, 18.68m);

        Assert.DoesNotContain(Fa3Validator.Validate(Utf8(xml)), e => e.IsBlocking);
    }

    [Fact]
    public void SchemaWarning_StaysBlocking()
    {
        Assert.True(new Fa3ValidationError(XmlSeverityType.Warning, 1, 1, "brak definicji").IsBlocking);
        Assert.True(new Fa3ValidationError(XmlSeverityType.Error, 1, 1, "błąd", "KSeF").IsBlocking);
    }

    // Wzór MF z podmienionymi wierszami (wszystkie 23%) i sumami.
    private static string WithRows(int count, string amounts, decimal net, decimal tax)
    {
        string rows = string.Concat(Enumerable.Range(1, count).Select(i =>
            $"<FaWiersz><NrWierszaFa>{i}</NrWierszaFa><P_7>Towar</P_7><P_8A>szt</P_8A><P_8B>1</P_8B>{amounts}<P_12>23</P_12></FaWiersz>"));
        string F(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        return Rows().Replace(ValidXml, rows)
            .Replace("<P_13_1>43.60</P_13_1>", $"<P_13_1>{F(net)}</P_13_1>", StringComparison.Ordinal)
            .Replace("<P_14_1>10.03</P_14_1>", $"<P_14_1>{F(tax)}</P_14_1>", StringComparison.Ordinal)
            .Replace("<P_15>53.63</P_15>", $"<P_15>{F(net + tax)}</P_15>", StringComparison.Ordinal);
    }

    [GeneratedRegex("<FaWiersz>.*</FaWiersz>", RegexOptions.Singleline)]
    private static partial Regex Rows();

    private static byte[] Utf8(string s) => new UTF8Encoding(false).GetBytes(s);
}
