// Copyright © 2026 Virich Pavlo. All rights reserved.
//
// Deterministic linter for A2v10 XAML. Validates element tags, properties,
// enum literals and attached properties against the reflection-generated
// JSON schema (RawSchema), plus a handful of USP project rules that the
// schema cannot express (Grid 1-based indices, Splitter arity, Selector Browse).
//
// A2v10 XAML is validated at RUNTIME only — a wrong property/enum yields a
// blank page, never a build error. This linter moves that class of failure to
// author time.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace A2v10XamlAutocomplete;

internal enum Severity { Error, Warning }

internal sealed class Diagnostic
{
    public string File { get; set; }
    public int Line { get; set; }
    public int Col { get; set; }
    public Severity Severity { get; set; }
    public string Rule { get; set; }
    public string Message { get; set; }

    public override string ToString()
    {
        string sev = Severity == Severity.Error ? "error" : "warning";
        return $"{File}({Line},{Col}): {sev} [{Rule}] {Message}";
    }
}

internal sealed class XamlLinter
{
    // The schema describes exactly this DSL. Elements in any other namespace
    // (e.g. clr-namespace:A2v10.Xaml.Report — print forms) are a different
    // control set and are not validated here.
    private const string UiNamespace = "clr-namespace:A2v10.Xaml;assembly=A2v10.Xaml";

    // Authorable framework types that are NOT A2v10.Xaml.XamlElement descendants,
    // so the reflection-generated schema does not model them. Accept the tag and
    // skip its own attribute checks; children are still validated.
    // ponytail: closed hardcoded set — if the platform adds another non-XamlElement
    //  authorable container, add it here (or teach SchemaGenerator to emit them).
    private static readonly HashSet<string> OpaqueElements = new()
    {
        "FilterDescription", "SortDescription", "GroupDescriptions",
        "Style", "Styles", "ComponentDictionary",
    };

    private readonly RawSchema _schema;

    public XamlLinter(RawSchema schema) => _schema = schema;

    private sealed class Frame
    {
        public string Tag;
        public int ChildElementCount;
        public bool HasAddOns;
    }

    public List<Diagnostic> Lint(string xaml, string fileName)
    {
        var diags = new List<Diagnostic>();
        var stack = new Stack<Frame>();

        var settings = new XmlReaderSettings
        {
            IgnoreComments = true,
            IgnoreWhitespace = true,
            IgnoreProcessingInstructions = true,
            DtdProcessing = DtdProcessing.Prohibit,
            CloseInput = true
        };

        try
        {
            using var sr = new StringReader(xaml);
            using var reader = XmlReader.Create(sr, settings);
            var li = reader as IXmlLineInfo;

            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                    HandleElement(reader, li, fileName, stack, diags);
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    if (stack.Count > 0)
                        EvaluateEndRules(stack.Pop(), li, fileName, diags);
                }
            }
        }
        catch (XmlException xe)
        {
            diags.Add(new Diagnostic
            {
                File = fileName,
                Line = xe.LineNumber,
                Col = xe.LinePosition,
                Severity = Severity.Error,
                Rule = "xml",
                Message = "Malformed XML: " + xe.Message
            });
        }

        return diags;
    }

    private void HandleElement(
        XmlReader reader, IXmlLineInfo li, string file,
        Stack<Frame> stack, List<Diagnostic> diags)
    {
        int line = li?.LineNumber ?? 0;
        int col = li?.LinePosition ?? 0;
        string prefix = reader.Prefix;
        string local = reader.LocalName;
        bool empty = reader.IsEmptyElement;

        // Elements outside the A2v10.Xaml UI namespace (report DSL, x:, sys:, …)
        // are not covered by this schema — track structure, skip validation.
        bool foreign = prefix.Length != 0 || reader.NamespaceURI != UiNamespace;
        bool dotted = !foreign && local.IndexOf('.') >= 0;   // property-element: Page.Toolbar

        if (foreign)
        {
            IncrementParent(stack);
        }
        else if (dotted)
        {
            ValidatePropertyElement(local, line, col, file, diags);
            MarkAddOns(local, stack);
            // property-elements are structure, not counted as child elements
        }
        else
        {
            IncrementParent(stack);
            if (!OpaqueElements.Contains(local))
            {
                ValidateElementExists(local, line, col, file, diags);
                ValidateAttributes(reader, li, local, file, diags);
                if (local == "Button")
                    CheckCopyReadOnlyGate(reader, line, col, file, diags);
            }
        }

        if (empty)
        {
            if (!foreign && !dotted)
                EvaluateEndRules(new Frame { Tag = local }, li, file, diags);
        }
        else
        {
            stack.Push(new Frame { Tag = dotted || foreign ? null : local });
        }
    }

    private static void IncrementParent(Stack<Frame> stack)
    {
        if (stack.Count > 0)
            stack.Peek().ChildElementCount++;
    }

    private static void MarkAddOns(string local, Stack<Frame> stack)
    {
        if (stack.Count == 0) return;
        var parent = stack.Peek();
        if (parent.Tag != null && local == parent.Tag + ".AddOns")
            parent.HasAddOns = true;
    }

    private void ValidateElementExists(
        string tag, int line, int col, string file, List<Diagnostic> diags)
    {
        if (!_schema.Elements.ContainsKey(tag))
            Add(diags, file, line, col, Severity.Error, "unknown-element",
                $"Unknown element '{tag}' — not an A2v10 XAML control.");
    }

    private void ValidatePropertyElement(
        string local, int line, int col, string file, List<Diagnostic> diags)
    {
        // Used rarely as an element form of an attached property (e.g. Grid.Row) — accept.
        if (_schema.AttachedProperties != null && _schema.AttachedProperties.ContainsKey(local))
            return;

        int dot = local.IndexOf('.');
        string owner = local.Substring(0, dot);
        string prop = local.Substring(dot + 1);

        if (!_schema.Elements.TryGetValue(owner, out var oinfo))
        {
            Add(diags, file, line, col, Severity.Error, "unknown-element",
                $"Unknown element '{owner}' in property-element '{local}'.");
            return;
        }
        if (oinfo.Properties == null || !oinfo.Properties.ContainsKey(prop))
            Add(diags, file, line, col, Severity.Error, "unknown-property",
                $"Property '{prop}' not found on element '{owner}' (property-element '{local}').");
    }

    private void ValidateAttributes(
        XmlReader reader, IXmlLineInfo li, string elementLocal,
        string file, List<Diagnostic> diags)
    {
        if (!reader.HasAttributes) return;

        _schema.Elements.TryGetValue(elementLocal, out var einfo);

        if (reader.MoveToFirstAttribute())
        {
            do
            {
                string ap = reader.Prefix;
                string aln = reader.LocalName;
                string val = reader.Value;
                int aline = li.LineNumber;
                int acol = li.LinePosition;

                if (aln == "xmlns" || ap == "xmlns") continue;   // namespace decls
                if (ap.Length != 0) continue;                    // x:Key, mc:..., sys:...

                if (aln.IndexOf('.') >= 0)
                    ValidateAttachedAttribute(aln, val, aline, acol, file, diags);
                else if (einfo != null) // unknown element already reported
                    ValidateNormalAttribute(einfo, elementLocal, aln, val, aline, acol, file, diags);
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
    }

    // A row-level «Копіювати» opens /<module>/<view>/copy — a NEW unsaved document, i.e. the same
    // create action as «Створити», so it must disappear under read-only just like the neighbouring
    // «Видалити». The gate is written by hand in every view (there is no shared row-command
    // component), and it was forgotten three times running: #16543 → #17052 → #17315 → #17319.
    //
    // The signal is the TARGET, not the neighbours: a Copy-icon Button whose command opens a
    // .../copy route (literal Url, {Bind CopyUrl}, or Dialog Action=Copy). That also keeps the
    // rule silent on the other Copy-icon controls — copy-to-clipboard Hyperlinks (not Buttons at
    // all) and Execute commands that already carry CheckReadOnly=True.
    // Not RegexOptions.Compiled: the linter is a short-lived process (one per XAML save via the
    // PostToolUse hook), and these patterns only run for Icon="Copy" buttons — a handful of matches
    // per run never repays the Reflection.Emit codegen that Compiled pays at static init.
    private static readonly Regex CopyRouteRx = new(
        @"Action\s*=\s*Copy\b|Url\s*=\s*'[^']*/copy'|Url\s*=\s*\{\s*Bind\s+CopyUrl\s*\}",
        RegexOptions.IgnoreCase);

    private static readonly Regex OpenOrDialogRx = new(
        @"\{\s*BindCmd\s+(Open|Dialog)\b", RegexOptions.IgnoreCase);

    private static void CheckCopyReadOnlyGate(
        XmlReader reader, int line, int col, string file, List<Diagnostic> diags)
    {
        string icon = reader.GetAttribute("Icon");
        if (!string.Equals(icon, "Copy", StringComparison.OrdinalIgnoreCase)) return;

        string cmd = reader.GetAttribute("Command");
        if (cmd == null || !OpenOrDialogRx.IsMatch(cmd) || !CopyRouteRx.IsMatch(cmd)) return;

        // Either gate is accepted: If= hides the button (project canon), CheckReadOnly greys it out.
        if (reader.GetAttribute("If") != null) return;
        if (cmd.IndexOf("CheckReadOnly=True", StringComparison.OrdinalIgnoreCase) >= 0) return;

        Add(diags, file, line, col, Severity.Warning, "copy-readonly-gate",
            "Row «Copy» button opens a /copy route (a create action) but is not gated for read-only. "
            + "Add If=\"{Bind !Root.$readOnly}\" — and check the index model emits [!!ReadOnly].");
    }

    private void ValidateAttachedAttribute(
        string key, string val, int line, int col, string file, List<Diagnostic> diags)
    {
        // USP rule: Grid indices are 1-based; 0 = auto-placement (element lands last, not first).
        if ((key == "Grid.Row" || key == "Grid.Col") && val.Trim() == "0")
        {
            Add(diags, file, line, col, Severity.Error, "grid-1-based",
                $"{key}=\"0\": Grid indices are 1-based; 0 means auto-placement, not the first cell.");
            return;
        }

        if (_schema.AttachedProperties == null
            || !_schema.AttachedProperties.TryGetValue(key, out var info))
        {
            Add(diags, file, line, col, Severity.Error, "unknown-attached",
                $"Unknown attached property '{key}'.");
            return;
        }

        if (info.IsEnum && !IsBinding(val))
            CheckEnum(info.Type, val, key, line, col, file, diags);
    }

    private void ValidateNormalAttribute(
        RawElementInfo einfo, string elementLocal, string attr, string val,
        int line, int col, string file, List<Diagnostic> diags)
    {
        if (einfo.Properties == null || !einfo.Properties.TryGetValue(attr, out var pinfo))
        {
            Add(diags, file, line, col, Severity.Error, "unknown-property",
                $"Property '{attr}' not found on element '{elementLocal}'.");
            return;
        }

        if (pinfo.IsEnum && !IsBinding(val))
            CheckEnum(pinfo.DeclaredType, val, attr, line, col, file, diags);
    }

    private void CheckEnum(
        string enumType, string val, string owner,
        int line, int col, string file, List<Diagnostic> diags)
    {
        // Nullable enum props carry a trailing '?' in DeclaredType (e.g. "TextAlign?"),
        // but the enum is registered under the non-nullable name — normalize before lookup.
        enumType = enumType?.TrimEnd('?');

        if (enumType == null
            || _schema.Enums == null
            || !_schema.Enums.TryGetValue(enumType, out var allowed))
            return; // enum type not in schema — cannot judge, stay silent

        // A few enum properties are [Flags]-like ("A, B"); check each token.
        foreach (var raw in val.Split(','))
        {
            string token = raw.Trim();
            if (token.Length == 0) continue;
            bool ok = false;
            foreach (var a in allowed)
                if (string.Equals(a, token, StringComparison.OrdinalIgnoreCase)) { ok = true; break; }
            if (!ok)
            {
                // Cap the allowed list so 250+-member enums (Icon) don't flood output.
                string allowedText = allowed.Count <= 40
                    ? string.Join(", ", allowed)
                    : string.Join(", ", allowed.Take(40)) + $", … ({allowed.Count} total)";
                Add(diags, file, line, col, Severity.Error, "invalid-enum",
                    $"Invalid value '{token}' for '{owner}'. Allowed: {allowedText}.");
            }
        }
    }

    private void EvaluateEndRules(
        Frame frame, IXmlLineInfo li, string file, List<Diagnostic> diags)
    {
        if (frame.Tag == null) return;

        if (frame.Tag == "Splitter" && frame.ChildElementCount != 2)
            Add(diags, file, li?.LineNumber ?? 0, li?.LinePosition ?? 0,
                Severity.Error, "splitter-arity",
                $"Splitter requires exactly two children (found {frame.ChildElementCount}).");

        if (frame.Tag == "Selector" && !frame.HasAddOns)
            Add(diags, file, li?.LineNumber ?? 0, li?.LinePosition ?? 0,
                Severity.Warning, "selector-browse",
                "Selector has no <Selector.AddOns> Browse hyperlink (project convention).");
    }

    private static bool IsBinding(string val)
    {
        string t = val.TrimStart();
        return t.Length > 0 && t[0] == '{';
    }

    private static void Add(
        List<Diagnostic> diags, string file, int line, int col,
        Severity sev, string rule, string message)
    {
        diags.Add(new Diagnostic
        {
            File = file, Line = line, Col = col,
            Severity = sev, Rule = rule, Message = message
        });
    }
}
