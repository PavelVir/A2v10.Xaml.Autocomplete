// Copyright © 2026 Virich Pavlo. All rights reserved.
//
// CLI: a2v10-lint <file.xaml> [...more.xaml] [-Schema <path>]
// Exit 0 = clean (warnings allowed), 1 = errors found, 2 = usage/infra failure.

using Newtonsoft.Json;

namespace A2v10XamlAutocomplete;

internal static class Program
{
    static int Main(string[] args)
    {
        var files = new List<string>();
        string schemaPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("-Schema", StringComparison.OrdinalIgnoreCase)
                || a.Equals("--schema", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length) schemaPath = args[++i];
            }
            else files.Add(a);
        }

        if (files.Count == 0)
        {
            Console.Error.WriteLine(
                "Usage: a2v10-lint <file.xaml> [...files] [-Schema <path>]");
            return 2;
        }

        schemaPath ??= Path.Combine(AppContext.BaseDirectory, "a2v10-xaml-schema.json");
        if (!File.Exists(schemaPath))
        {
            Console.Error.WriteLine($"Schema not found: {schemaPath}");
            return 2;
        }

        RawSchema raw;
        try
        {
            raw = JsonConvert.DeserializeObject<RawSchema>(File.ReadAllText(schemaPath));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Schema load error: {ex.Message}");
            return 2;
        }
        if (raw?.Elements == null)
        {
            Console.Error.WriteLine("Schema has no elements — wrong or corrupt file.");
            return 2;
        }

        var linter = new XamlLinter(raw);
        int errors = 0, warnings = 0;

        foreach (var f in files)
        {
            if (!File.Exists(f))
            {
                Console.Error.WriteLine($"{f}: file not found");
                errors++;
                continue;
            }
            string text;
            try { text = File.ReadAllText(f); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{f}: read error — {ex.Message}");
                errors++;
                continue;
            }

            foreach (var d in linter.Lint(text, f))
            {
                Console.WriteLine(d.ToString());
                if (d.Severity == Severity.Error) errors++;
                else warnings++;
            }
        }

        return errors > 0 ? 1 : 0;
    }
}
