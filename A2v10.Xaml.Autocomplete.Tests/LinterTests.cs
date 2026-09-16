// Copyright © 2026 Virich Pavlo. All rights reserved.

using System.Linq;
using Xunit;

namespace A2v10XamlAutocomplete.Tests;

public class LinterTests
{
    private static readonly XamlLinter Linter =
        new XamlLinter(XamlSchemaLoader.LoadFromResource());

    private const string Ns = "clr-namespace:A2v10.Xaml;assembly=A2v10.Xaml";

    private static System.Collections.Generic.List<Diagnostic> Lint(string body)
        => Linter.Lint($"<Page xmlns=\"{Ns}\">{body}</Page>", "test.xaml");

    private static bool HasRule(
        System.Collections.Generic.List<Diagnostic> d, string rule, Severity severity = Severity.Error)
        => d.Any(x => x.Rule == rule && x.Severity == severity);

    [Fact]
    public void CleanPage_HasNoErrors()
    {
        // Style="Green" is a valid ButtonStyle alias (== Success) — must NOT flag.
        var d = Lint(@"<Grid><Button Content=""@[Ok]"" Style=""Green"" Icon=""Calc"" /></Grid>");
        Assert.DoesNotContain(d, x => x.Severity == Severity.Error);
    }

    [Fact]
    public void UnknownElement_IsFlagged()
        => Assert.True(HasRule(Lint("<Buton />"), "unknown-element"));

    [Fact]
    public void UnknownProperty_OnHyperlink_IsFlagged()
    {
        // Hyperlink is not a Button — it has no Primary.
        var d = Lint(@"<Hyperlink Primary=""True"">x</Hyperlink>");
        Assert.True(HasRule(d, "unknown-property"));
    }

    [Fact]
    public void StaticContent_IsFlagged()
    {
        // Static has no Content (use Value).
        var d = Lint(@"<Static Content=""x"" />");
        Assert.True(HasRule(d, "unknown-property"));
    }

    [Fact]
    public void BadEnum_Icon_IsFlagged()
    {
        // Icon="Calculator" — the enum member is Calc.
        var d = Lint(@"<Button Icon=""Calculator"" />");
        Assert.True(HasRule(d, "invalid-enum"));
    }

    [Fact]
    public void GridZeroIndex_IsFlagged()
    {
        var d = Lint(@"<Grid><Button Grid.Row=""0"" /></Grid>");
        Assert.True(HasRule(d, "grid-1-based"));
    }

    [Fact]
    public void SplitterArity_IsFlagged()
    {
        var d = Lint(@"<Splitter><Grid /></Splitter>");
        Assert.True(HasRule(d, "splitter-arity"));
    }

    [Fact]
    public void SplitterWithTwoChildren_IsClean()
    {
        var d = Lint(@"<Splitter><Grid /><Grid /></Splitter>");
        Assert.False(HasRule(d, "splitter-arity"));
    }

    [Fact]
    public void Binding_Value_IsNotEnumChecked()
    {
        // Value in braces is a binding — enum literal check must be skipped.
        var d = Lint(@"<Button Icon=""{Bind Whatever}"" />");
        Assert.False(HasRule(d, "invalid-enum"));
    }

    [Fact]
    public void ForeignNamespace_ReportDsl_IsSkipped()
    {
        // Print-form DSL uses a different assembly — must not be validated here.
        const string report =
            "<Page xmlns=\"clr-namespace:A2v10.Xaml.Report;assembly=A2v10.Xaml.Report\">" +
            "<Bogus WhoKnows=\"x\" /></Page>";
        var d = Linter.Lint(report, "report.xaml");
        Assert.DoesNotContain(d, x => x.Severity == Severity.Error);
    }

    [Fact]
    public void NullableEnum_BadValue_IsFlagged()
    {
        // SheetCell.Align is TextAlign? — trailing '?' must not defeat the enum check.
        var d = Lint(@"<SheetCell Align=""Bogus"" />");
        Assert.True(HasRule(d, "invalid-enum"));
    }

    [Fact]
    public void NullableEnum_GoodValue_IsClean()
    {
        var d = Lint(@"<SheetCell Align=""Center"" />");
        Assert.False(HasRule(d, "invalid-enum"));
    }

    [Fact]
    public void OpaqueElement_SortDescription_IsAccepted()
    {
        // <CollectionView.Sort><SortDescription/> — only property-element form exists;
        // SortDescription is not a XamlElement, so it must be allowlisted.
        var d = Lint(
            @"<CollectionView><CollectionView.Sort>" +
            @"<SortDescription Property=""Name"" Dir=""Desc"" />" +
            @"</CollectionView.Sort></CollectionView>");
        Assert.DoesNotContain(d, x => x.Severity == Severity.Error);
    }

    [Fact]
    public void OpaqueElement_FilterDescription_IsAccepted()
    {
        var d = Lint(
            @"<CollectionView><CollectionView.Filter>" +
            @"<FilterDescription Property=""Name"" DataType=""String"" />" +
            @"</CollectionView.Filter></CollectionView>");
        Assert.DoesNotContain(d, x => x.Severity == Severity.Error);
    }

    // ---- copy-readonly-gate (#17319) — a warning-level rule, hence the explicit Severity ----------
    [Fact]
    public void CopyButton_LiteralCopyUrl_Ungated_IsFlagged()
    {
        var d = Lint(@"<Button Command=""{BindCmd Open, Argument={Bind}, Url='/act/invoice/copy'}"" Icon=""Copy"" />");
        Assert.True(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }

    [Fact]
    public void CopyButton_DialogActionCopy_Ungated_IsFlagged()
    {
        var d = Lint(@"<Button Command=""{BindCmd Dialog, Action=Copy, Argument={Bind}, Url='/catalog/agreement/copy'}"" Icon=""Copy"" />");
        Assert.True(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }

    [Fact]
    public void CopyButton_BoundCopyUrl_Ungated_IsFlagged()
    {
        var d = Lint(@"<Button Command=""{BindCmd Open, Argument={Bind}, Url={Bind CopyUrl}}"" Icon=""Copy"" />");
        Assert.True(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }

    [Fact]
    public void CopyButton_GatedByIf_IsClean()
    {
        var d = Lint(@"<Button Command=""{BindCmd Open, Argument={Bind}, Url='/act/invoice/copy'}"" Icon=""Copy"" If=""{Bind !Root.$readOnly}"" />");
        Assert.False(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }

    // CheckReadOnly=True greys the button out instead of hiding it — also a gate, so no warning.
    // The command must be Open/Dialog on a /copy route, otherwise the rule bails out one guard earlier
    // and the test would pass without ever reaching the CheckReadOnly branch.
    [Fact]
    public void CopyButton_CheckReadOnly_IsClean()
    {
        var d = Lint(@"<Button Command=""{BindCmd Dialog, Action=Copy, CheckReadOnly=True, Argument={Bind}, Url='/catalog/agreement/copy'}"" Icon=""Copy"" />");
        Assert.False(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }

    // plan/basicplan/index.view.xaml: Copy as an Execute command — a different family the rule does not
    // police at all (it never navigates to a /copy route), so it must stay silent regardless of gating.
    [Fact]
    public void CopyButton_ExecuteCommand_IsOutOfScope()
    {
        var d = Lint(@"<Button Command=""{BindCmd Execute, CommandName=copyPlan, Argument={Bind}}"" Icon=""Copy"" />");
        Assert.False(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }

    [Fact]
    public void CopyToClipboardHyperlink_IsClean()
    {
        // settings/profile: Icon="Copy" on a Hyperlink copies a value to the clipboard — not a create action.
        var d = Lint(@"<Hyperlink Command=""{BindCmd Execute, CommandName='copyKey', Argument={Bind}}"" Icon=""Copy"" />");
        Assert.False(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }

    [Fact]
    public void EditButton_IsClean()
    {
        var d = Lint(@"<Button Command=""{BindCmd Open, Argument={Bind}, Url='/act/invoice/edit'}"" Icon=""Edit"" />");
        Assert.False(HasRule(d, "copy-readonly-gate", Severity.Warning));
    }
}
