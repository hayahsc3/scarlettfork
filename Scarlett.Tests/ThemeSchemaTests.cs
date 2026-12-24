using Json.Schema;
using Scarlett.Layout;
using Scarlett.Authoring;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds the JSON Schemas in docs/theme-schema to the layout catalog and the parser: the committed files are the
    /// ones the catalog gives, the bundled themes follow them, the fields they give are the ones the parser reads, and
    /// their patterns accept what the code accepts.
    /// </summary>
    public sealed class ThemeSchemaTests
    {
        private static readonly Dictionary<string, string> Generated = ThemeSchemas.All().ToDictionary(s => s.File, s => s.Json);

        internal static string RepoRoot() => Path.GetFullPath(Path.Combine(LayoutCatalogTests.DefaultPackageFolder(), "..", "..", ".."));

        private static string SchemaFolder() => Path.Combine(RepoRoot(), "docs", "theme-schema");

        [Fact]
        public void TheCommittedSchemasAreTheOnesTheCatalogGives()
        {
            const string again = "The schemas in docs/theme-schema are out of date with the layout catalog. Write them again with " +
                "\"dotnet run --project tools/theme-check -- schemas docs/theme-schema\" and commit them.";
            foreach (var (file, json) in Generated)
            {
                string path = Path.Combine(SchemaFolder(), file);
                Assert.True(File.Exists(path), $"{file} is missing. {again}");
                // A checkout may turn the line ends into CRLF; the content is what counts.
                string committed = File.ReadAllText(path).Replace("\r\n", "\n");
                Assert.True(committed == json, $"{file} differs. {again}");
            }
            var files = Directory.GetFiles(SchemaFolder()).Select(f => new FileInfo(f).Name).OrderBy(f => f, StringComparer.Ordinal);
            Assert.Equal(Generated.Keys.OrderBy(f => f, StringComparer.Ordinal), files);
        }

        // ── The bundled themes ───────────────────────────────────────────────

        // Every theme package in Scarlett/Themes and in the tests' fixtures (a package of every kind of file), found by its
        // manifest, so a new one is checked without being named here.
        public static IEnumerable<object[]> BundledThemes() =>
            ThemeFolders().SelectMany(Directory.GetDirectories).Where(folder => File.Exists(Path.Combine(folder, ThemeLoader.ManifestFile)))
                .Select(folder => new object[] { Path.GetFileName(folder)! }).OrderBy(id => (string)id[0], StringComparer.Ordinal);

        private static string[] ThemeFolders() =>
            new[] { Path.Combine(RepoRoot(), "Scarlett", "Themes"), Path.Combine(RepoRoot(), "Scarlett.Tests", "Fixtures", "Themes") };

        internal static string BundledFolder(string id) => ThemeFolders().Select(folder => Path.Combine(folder, id)).First(Directory.Exists);

        /// <summary>
        /// A theme folder in Scarlett/Themes reaches the player only when the project embeds it and OfficialThemes lists it,
        /// and each of its files is checked only when theme.json names it.
        /// </summary>
        [Fact]
        public void EveryBundledThemeIsEmbeddedListedAndHasNoFileItsThemeLeavesOut()
        {
            var folders = Directory.GetDirectories(ThemeFolders()[0]);
            Assert.Equal(Scarlett.Extensions.OfficialThemes.Ids.OrderBy(id => id, StringComparer.Ordinal), folders.Select(f => Path.GetFileName(f)!).OrderBy(id => id, StringComparer.Ordinal));
            string project = File.ReadAllText(Path.Combine(RepoRoot(), "Scarlett", "Scarlett.csproj"));
            foreach (string folder in folders)
            {
                string id = Path.GetFileName(folder);
                Assert.True(project.Contains($@"<EmbeddedResource Include=""Themes\{id}\**\*.json"" LogicalName=""Scarlett.Themes.{id}/", StringComparison.Ordinal),
                    $"{id} is in Scarlett/Themes but Scarlett.csproj doesn't embed it, so it is missing from the app.");
            }
            foreach (string folder in ThemeFolders().SelectMany(Directory.GetDirectories))
            {
                string themeFile = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, ThemeLoader.ManifestFile)))!["theme"]!.GetValue<string>();
                var theme = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, themeFile)))!.AsObject();
                var named = new[] { "layouts", "templates" }.SelectMany(part => theme[part]?.AsObject() ?? new JsonObject()).Select(entry => entry.Value!.GetValue<string>())
                    .Append(ThemeLoader.ManifestFile).Append(themeFile).ToHashSet(StringComparer.Ordinal);
                var left = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(folder, f).Replace(Path.DirectorySeparatorChar, '/')).Where(f => !named.Contains(f)).ToList();
                Assert.True(left.Count == 0, $"{Path.GetFileName(folder)}: {themeFile} names none of these, so they are never used or checked: {string.Join(", ", left)}");
            }
        }

        [Theory]
        [MemberData(nameof(BundledThemes))]
        public void ABundledThemeFollowsTheSchemas(string id)
        {
            string folder = BundledFolder(id);
            string Read(string path) => File.ReadAllText(Path.Combine(folder, path));

            AssertValid(ThemeSchemas.ManifestSchema, Read(ThemeLoader.ManifestFile), ThemeLoader.ManifestFile);
            string themeFile = JsonNode.Parse(Read(ThemeLoader.ManifestFile))!["theme"]!.GetValue<string>();
            string theme = Read(themeFile);
            AssertValid(ThemeSchemas.ThemeSchema, theme, themeFile);
            var definition = JsonNode.Parse(theme)!.AsObject();
            foreach (var (_, value) in definition["layouts"]?.AsObject() ?? new JsonObject())
            {
                string path = value!.GetValue<string>();
                AssertValid(ThemeSchemas.LayoutSchema, Read(path), path);
            }
            foreach (var (_, value) in definition["templates"]?.AsObject() ?? new JsonObject())
            {
                string path = value!.GetValue<string>();
                if (path != ThemeDefinition.BuiltIn) AssertValid(ThemeSchemas.TemplateSchema, Read(path), path);
            }
        }

        // ── Mistakes ─────────────────────────────────────────────────────────

        [Theory]
        // An unknown node type, a misspelt part and a property a text doesn't have.
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "stak" } } }""")]
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "part", "name": "home.hero.butons" } } }""")]
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "text", "text": "Hi", "fill": "accent" } } }""")]
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "carousel", "items": "home.games", "tileAlign": "middle" } } }""")]
        // A feed that is no surface's, a size token where a color goes, and a surface that doesn't exist.
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "text", "feed": "home.gmes" } } }""")]
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "text", "text": "Hi", "color": "body" } } }""")]
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "hom", "variants": { "default": { "type": "stack" } } }""")]
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "carousel", "tileScale": "large" } } }""")]
        // A carousel on any feed takes a carousel's properties only (whether it is Home's own row is the validator's).
        [InlineData(ThemeSchemas.LayoutSchema, """{ "surface": "home", "variants": { "default": { "type": "carousel", "items": "home.quick-resume", "tiles": "card" } } }""")]
        // A smart primitive in a template, and a state Scarlett doesn't know.
        [InlineData(ThemeSchemas.TemplateSchema, """{ "name": "card", "root": { "type": "carousel" } }""")]
        [InlineData(ThemeSchemas.TemplateSchema, """{ "name": "card", "root": { "type": "text", "field": "title" }, "states": { "hovered": {} } }""")]
        // A token in the wrong section, a color that isn't one, and a built-in template Scarlett doesn't have.
        [InlineData(ThemeSchemas.ThemeSchema, """{ "apiVersion": 1, "colors": { "body": "#FFFFFF" } }""")]
        [InlineData(ThemeSchemas.ThemeSchema, """{ "apiVersion": 1, "colors": { "accent": "red" } }""")]
        [InlineData(ThemeSchemas.ThemeSchema, """{ "apiVersion": 1, "templates": { "game-row": "builtIn" } }""")]
        // A package that isn't a theme, and an ID that isn't lowercase reverse-DNS.
        [InlineData(ThemeSchemas.ManifestSchema, """{ "schemaVersion": 1, "kind": "plugin", "apiVersion": 1, "id": "example.midnight", "name": "Midnight", "version": "1.0.0", "theme": "theme.json" }""")]
        [InlineData(ThemeSchemas.ManifestSchema, """{ "schemaVersion": 1, "kind": "theme", "apiVersion": 1, "id": "Midnight", "name": "Midnight", "version": "1.0.0", "theme": "theme.json" }""")]
        public void TheSchemasFlagMistakes(string schema, string json) => Assert.NotEmpty(SchemaErrors(schema, json));

        [Theory]
        [InlineData("bottom")]
        [InlineData("top")]
        public void TheLayoutSchemaAcceptsHomeRowTileAlignment(string tileAlign) =>
            AssertValid(ThemeSchemas.LayoutSchema,
                "{\"surface\":\"home\",\"variants\":{\"default\":{\"type\":\"carousel\",\"items\":\"home.games\",\"tileAlign\":\"" + tileAlign + "\"}}}",
                "layouts/home.json");

        [Theory]
        [InlineData("top", true)]
        [InlineData("bottom", true)]
        [InlineData("hidden", true)]
        [InlineData("sideways", false)]
        public void TheLayoutSchemaKnowsEveryPlaceForQuickResumeLabels(string place, bool valid)
        {
            string json = "{\"surface\":\"home\",\"variants\":{\"default\":{\"type\":\"carousel\",\"items\":\"home.games\",\"quickResumeLabels\":\"" + place + "\"}}}";
            if (valid) AssertValid(ThemeSchemas.LayoutSchema, json, "layouts/home.json");
            else Assert.NotEmpty(SchemaErrors(ThemeSchemas.LayoutSchema, json));
        }

        // ── The fields against the parser ────────────────────────────────────

        [Fact]
        public void HomeCarouselScaleOptionsAreOptionalNumbers()
        {
            AssertValid(ThemeSchemas.LayoutSchema, """
                { "surface": "home", "variants": { "default": { "type": "carousel", "tileScale": 1.2, "focusScale": 0.9,
                  "tileAlign": "top" } } }
                """, "layout.json");
        }

        [Fact]
        public void TheLayoutSchemaAcceptsHomeRowFocusOptions()
        {
            AssertValid(ThemeSchemas.LayoutSchema, """
                { "surface": "home", "variants": { "default": { "type": "carousel", "focusAnchor": 2, "showFocusTitle": true } } }
                """, "layout.json");
            Assert.NotEmpty(SchemaErrors(ThemeSchemas.LayoutSchema, """
                { "surface": "home", "variants": { "default": { "type": "carousel", "focusAnchor": 2.5, "showFocusTitle": "true" } } }
                """));
        }

        [Fact]
        public void HomeMediaPartSchemaAcceptsOnlyLimitsInRange()
        {
            const string prefix = """{"surface":"home","variants":{"default":{"type":"part","name":"home.hero.media","limit":""";
            AssertValid(ThemeSchemas.LayoutSchema, prefix + "4}}}", "layout.json");
            AssertValid(ThemeSchemas.LayoutSchema, prefix + "20}}}", "layout.json");
            Assert.NotEmpty(SchemaErrors(ThemeSchemas.LayoutSchema, prefix + "0}}}"));
            Assert.NotEmpty(SchemaErrors(ThemeSchemas.LayoutSchema, prefix + "21}}}"));
            Assert.NotEmpty(SchemaErrors(ThemeSchemas.LayoutSchema, prefix + "2.5}}}"));
        }

        [Theory]
        [InlineData("true")]
        [InlineData("false")]
        public void HomeMediaShowLabelSchemaAcceptsBooleans(string showLabel)
        {
            string json = "{\"surface\":\"home\",\"variants\":{\"default\":{\"type\":\"part\",\"name\":\"home.hero.media\",\"showLabel\":" + showLabel + "}}}";
            AssertValid(ThemeSchemas.LayoutSchema, json, "layout.json");
        }

        [Theory]
        [InlineData("\"true\"")]
        [InlineData("1")]
        [InlineData("null")]
        public void HomeMediaShowLabelSchemaRejectsNonBooleans(string showLabel)
        {
            string json = "{\"surface\":\"home\",\"variants\":{\"default\":{\"type\":\"part\",\"name\":\"home.hero.media\",\"showLabel\":" + showLabel + "}}}";
            Assert.NotEmpty(SchemaErrors(ThemeSchemas.LayoutSchema, json));
        }

        [Fact]
        public void EveryFileFieldTheSchemasGiveIsOneTheParserReads()
        {
            var problems = new List<LayoutProblem>();
            LayoutParser.ParseManifest("manifest.json", Object(ThemeSchemas.ManifestFields.Select(f => (f, f.EndsWith("Version") ? "1" : "\"a.b\""))), problems);
            LayoutParser.ParseTheme("theme.json", Object(ThemeSchemas.ThemeFields.Select(f => (f, f switch
            {
                "apiVersion" => "1",
                "base" => "\"a.b\"",
                _ => "{}",
            }))), problems);
            LayoutParser.ParseLayout("layout.json", Object(ThemeSchemas.LayoutFields.Select(f => (f, f == "surface" ? "\"home\"" : "{}"))), problems);
            LayoutParser.ParseTemplate("template.json", Object(ThemeSchemas.TemplateFields.Select(f => (f, f switch
            {
                "name" => "\"card\"",
                "root" => """{ "type": "text", "field": "title", "when": """ + Object(ThemeSchemas.WhenFields.Select(w => (w, w is "not" ? "true" : "\"x\""))) + " }",
                _ => """{ "focused": """ + Object(ThemeSchemas.StateFields.Select(s => (s, s == "set" ? "{}" : "0"))) + " }",
            }))), problems);
            // A "when" with both a feed and a field is an error of its own; nothing here is an ignored field.
            Assert.DoesNotContain(problems, p => p.Message.Contains("so it is ignored"));

            // The check can tell: a field the parser doesn't read is reported as ignored.
            LayoutParser.ParseManifest("manifest.json", """{ "colour": "red" }""", problems);
            Assert.Contains(problems, p => p.Message.Contains("so it is ignored"));
        }

        [Fact]
        public void TheParserSkipsTheSchemaFieldInEveryKindOfFile()
        {
            const string schema = "\"$schema\": \"../docs/theme-schema/layout.schema.json\", ";
            var problems = new List<LayoutProblem>();
            LayoutParser.ParseManifest("manifest.json", "{ " + schema + "\"id\": \"a.b\" }", problems);
            LayoutParser.ParseTheme("theme.json", "{ " + schema + "\"apiVersion\": 1 }", problems);
            LayoutParser.ParseLayout("layout.json", "{ " + schema + "\"surface\": \"home\", \"variants\": {} }", problems);
            LayoutParser.ParseTemplate("template.json", "{ " + schema + "\"name\": \"card\", \"root\": { \"type\": \"spacer\" } }", problems);
            Assert.Empty(problems.Select(p => p.ToString()));

            // Every schema lets a file name its schema too.
            foreach (var (_, json) in Generated)
                Assert.NotNull(JsonNode.Parse(json)!["properties"]![LayoutParser.SchemaKey]);
        }

        [Fact]
        public void EveryNodeFieldTheSchemasGiveIsOneTheParserReads()
        {
            var schema = JsonNode.Parse(Generated[ThemeSchemas.LayoutSchema])!;
            foreach (var item in schema["definitions"]!["node"]!["allOf"]!.AsArray())
            {
                var branch = item!;
                string type = branch["if"]!["properties"]![LayoutNode.TypeKey]!["const"]!.GetValue<string>();
                var spec = LayoutCatalog.NodeTypes[type];
                foreach (var name in branch["then"]!["propertyNames"]!["enum"]!.AsArray())
                {
                    string field = name!.GetValue<string>();
                    if (field == LayoutNode.TypeKey || spec.Properties.ContainsKey(field)) continue;
                    // A part's parameters are its own properties too.
                    if (spec.Kind == NodeKind.Part && LayoutCatalog.Surfaces.Values.Any(s => s.Parts.Values.Any(p => p.Parameters.ContainsKey(field)))) continue;
                    string value = field switch
                    {
                        LayoutNode.WhenKey => """{ "feed": "home.games" }""",
                        LayoutNode.FocusKey => """{ "start": "x" }""",
                        LayoutNode.ChildrenKey => "[]",
                        LayoutNode.TrailingKey => """{ "type": "spacer" }""",
                        "row" or "column" or "rowSpan" or "columnSpan" => "1",
                        _ => "\"center\"",
                    };
                    var problems = new List<LayoutProblem>();
                    var node = LayoutParser.ParseLayout("layout.json",
                        $$"""{ "surface": "home", "variants": { "default": { "type": "{{type}}", "{{field}}": {{value}} } } }""", problems)!.Variants["default"];
                    // A field the parser reads itself never ends up among the node type's own properties.
                    Assert.False(node.Properties.ContainsKey(field), $"The schema gives a \"{type}\" the field \"{field}\", which the parser doesn't read as a node's field.");
                }
            }
        }

        private static string Object(IEnumerable<(string Name, string Json)> fields) =>
            "{ " + string.Join(", ", fields.Select(f => $"\"{f.Name}\": {f.Json}")) + " }";

        // ── Patterns against the code ────────────────────────────────────────

        [Theory]
        [InlineData("example.midnight")]
        [InlineData("scarlett.dev.list-home")]
        [InlineData("a1.b-2.c3")]
        [InlineData("midnight")]
        [InlineData("Example.midnight")]
        [InlineData("example..midnight")]
        [InlineData("example.-midnight")]
        [InlineData("example.midnight-")]
        [InlineData(".example")]
        [InlineData("example.mid--night")]
        [InlineData("example.mid_night")]
        public void ThePackageIdPatternAcceptsWhatTheLoaderAccepts(string id) =>
            Assert.Equal(ThemeLoader.IsPackageId(id), Regex.IsMatch(id, ThemeSchemas.PackageIdPattern));

        [Theory]
        [InlineData("*")]
        [InlineData("2*")]
        [InlineData("1.5*")]
        [InlineData(".5*")]
        [InlineData("5.*")]
        [InlineData("-1*")]
        [InlineData("2 *")]
        [InlineData("auto")]
        [InlineData("1e2*")]
        public void TheStarPatternAcceptsWhatTheResolverAccepts(string length) =>
            Assert.Equal(LayoutValues.TryParseStar(length, out _), Regex.IsMatch(length, ThemeSchemas.StarPattern));

        [Theory]
        [InlineData("#84E08C")]
        [InlineData("#ff84e08c")]
        [InlineData("#84E08")]
        [InlineData("84E08C")]
        [InlineData("#84E08G")]
        [InlineData("#84E08C0")]
        public void TheColorPatternAcceptsWhatTheValidatorAccepts(string color) =>
            Assert.Equal(LayoutValues.TryParseColor(color, out _), Regex.IsMatch(color, ThemeSchemas.ColorPattern));

        // ── Helpers ──────────────────────────────────────────────────────────

        private static void AssertValid(string schema, string json, string file)
        {
            var errors = SchemaErrors(schema, json);
            Assert.True(errors.Count == 0, $"{file} doesn't follow {schema}:\n{string.Join("\n", errors)}");
        }

        /// <summary>What a schema finds wrong with a file, one line each; empty when the file follows it.</summary>
        private static List<string> SchemaErrors(string schema, string json)
        {
            var results = JsonSchema.FromText(Generated[schema]).Evaluate(JsonNode.Parse(json), new EvaluationOptions { OutputFormat = OutputFormat.List });
            var errors = new List<string>();
            if (results.IsValid) return errors;
            void Add(EvaluationResults r)
            {
                if (r.Errors == null) return;
                foreach (var (keyword, message) in r.Errors) errors.Add($"{r.InstanceLocation}: {keyword}: {message}");
            }
            Add(results);
            foreach (var detail in results.Details) Add(detail);
            if (errors.Count == 0) errors.Add("The file doesn't follow the schema.");
            return errors;
        }
    }
}
