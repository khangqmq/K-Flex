using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

var root = Path.GetFullPath(args.Single());
var backend = Path.Combine(root, "apps", "backend");
var source = Path.Combine(backend, "src");
var platformProject = Path.Combine(source, "Platform", "Platform.csproj");
string[] modules = ["Activity", "Billing", "Catalog", "Identity", "Media", "Playback", "Search"];
var schemas = modules.Append("Platform").Select(name => name.ToLowerInvariant()).ToHashSet();
var publicFunctions = new HashSet<string>();
var relations = new HashSet<string>();
var diagnostics = new HashSet<string>();

// shortcut: schema ownership is checked in literal SQL and compile-time C# strings, review runtime-built identifiers when introduced.
var lexer = new Regex("""
    --[^\r\n]* | /\*(?>[^*/]+|/(?!\*)|\*(?!/)|(?<nested>/\*)|(?<-nested>\*/))*(?(nested)(?!))\*/
    | (?<body>(?<tag>\$(?:[a-z_][a-z_0-9]*)?\$)[\s\S]*?(?-i:\k<tag>))
    | (?<string>(?:[eE]'(?:\\[\s\S]|''|[^'\\])*'|'(?:''|[^'])*'))
    | "(?:""|[^"])*" | [a-z_][a-z_0-9$]* | :: | [^\s]
    """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant);

foreach (var module in modules.Append("Platform"))
{
    var directory = module == "Platform" ? Path.Combine(source, module) : Path.Combine(source, "Modules", module);
    var path = Path.Combine(directory, $"{module}.csproj");
    var project = XDocument.Load(path, LoadOptions.SetLineInfo);
    foreach (var reference in project.Descendants("ProjectReference"))
    {
        var include = reference.Attribute("Include")?.Value ?? "";
        var target = Path.GetFullPath(Path.Combine(directory, include.Replace('\\', '/')));
        if (module == "Platform" || !target.Equals(platformProject,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            Report(path, ((IXmlLineInfo)reference).LineNumber, $"{module} cannot reference '{include}'. Module projects may reference Platform.");
    }
    foreach (var friend in project.Descendants("InternalsVisibleTo"))
        Report(path, ((IXmlLineInfo)friend).LineNumber, $"{module} cannot expose its internal types to other assemblies.");
}

var definitions = new List<(string Path, int Line, string Schema, string Sql)>();
foreach (var path in Directory.EnumerateFiles(Path.Combine(backend, "migrations"), "*.sql").Order())
{
    var sql = SourceText.From(File.ReadAllText(path));
    var tokens = Tokenize(sql.ToString());
    CheckSql(path, "", sql.ToString(), 1, searchPathOnly: true);
    for (var i = 0; i < tokens.Length; i++)
    {
        if (Word(tokens, i) != "create")
            continue;
        var kindIndex = Word(tokens, i + 1) == "or" && Word(tokens, i + 2) == "replace" ? i + 3 : i + 1;
        if (Word(tokens, kindIndex) == "materialized" && Word(tokens, kindIndex + 1) == "view")
            kindIndex++;
        var kind = Word(tokens, kindIndex);
        var nameIndex = kindIndex + 1;
        if (Word(tokens, nameIndex) == "if" && Word(tokens, nameIndex + 1) == "not" && Word(tokens, nameIndex + 2) == "exists")
            nameIndex += 3;
        var qualifiedName = Word(tokens, nameIndex + 1) == ".";
        var schema = qualifiedName ? Word(tokens, nameIndex) : "public";
        if (qualifiedName)
            nameIndex += 2;
        var name = Word(tokens, nameIndex);

        if (schemas.Contains(schema) && kind is "view" or "sequence" or "table")
            relations.Add($"{schema}.{name}");
        if (kind == "view")
        {
            var endIndex = Array.FindIndex(tokens, nameIndex + 1, token => token.Value == ";");
            var start = tokens[i].Index;
            var endPosition = endIndex == -1 ? sql.Length : tokens[endIndex].Index;
            definitions.Add((path, sql.Lines.GetLineFromPosition(start).LineNumber + 1, schema,
                sql.ToString(TextSpan.FromBounds(start, endPosition))));
            i = endIndex == -1 ? tokens.Length : endIndex;
            continue;
        }
        if (kind is not ("function" or "procedure"))
            continue;

        var end = nameIndex + 1;
        while (end < tokens.Length && tokens[end].Value != ";" && !tokens[end].Groups["body"].Success)
            end++;
        if (end == tokens.Length || !tokens[end].Groups["body"].Success || Word(tokens, end - 1) != "as")
        {
            Report(path, sql.Lines.GetLineFromPosition(tokens[i].Index).LineNumber + 1,
                $"Use AS with a dollar-quoted body for {schema}.{name} so the boundary check can inspect it.");
            continue;
        }

        if (kind == "function" && schemas.Contains(schema) && name.StartsWith("api_", StringComparison.Ordinal))
            publicFunctions.Add($"{schema}.{name}");
        var token = tokens[end];
        var tagLength = token.Groups["tag"].Length;
        definitions.Add((path, sql.Lines.GetLineFromPosition(token.Index).LineNumber + 1, schema, token.Value[tagLength..^tagLength]));
        i = end;
    }
}

foreach (var definition in definitions)
    CheckSql(definition.Path, definition.Schema, definition.Sql, definition.Line);

foreach (var (directory, owner) in modules.Select(module => ($"Modules/{module}", module.ToLowerInvariant()))
    .Concat([("Platform", "platform"), ("Api", "api"), ("Worker", "worker")]))
{
    var path = Path.Combine(source, directory);
    if (!Directory.Exists(path))
        continue;
    var files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
        .Where(file => !Path.GetRelativePath(path, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
        .ToArray();
    foreach (var sqlPath in files.Where(file => Path.GetExtension(file) == ".sql"))
        CheckSql(sqlPath, owner, File.ReadAllText(sqlPath), 1);

    var trees = files.Where(file => Path.GetExtension(file) == ".cs")
        .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file)).ToArray();
    var compilation = CSharpCompilation.Create("ModuleBoundaryCheck", trees,
        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
    foreach (var tree in trees)
    {
        var model = compilation.GetSemanticModel(tree);
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            var line = tree.GetLineSpan(node.Span).StartLinePosition.Line + 1;
            if (schemas.Contains(owner) && node is AttributeSyntax attribute &&
                attribute.Name.GetLastToken().ValueText is "InternalsVisibleTo" or "InternalsVisibleToAttribute")
                Report(tree.FilePath, line, $"{owner} cannot expose its internal types to other assemblies.");

            if (node is ExpressionSyntax expression && IsStringCandidate(expression) &&
                model.GetConstantValue(expression) is { HasValue: true, Value: string literal })
                CheckSql(tree.FilePath, owner, literal, StringLine(tree, expression, line), standalone: true);
            else if (node is InterpolatedStringTextSyntax fragment &&
                !model.GetConstantValue((ExpressionSyntax)fragment.Parent!).HasValue)
                CheckSql(tree.FilePath, owner, fragment.TextToken.ValueText, line, standalone: true);
        }
    }
}

foreach (var diagnostic in diagnostics.Order())
    Console.WriteLine(diagnostic);
if (diagnostics.Count > 0)
    return 1;
Console.WriteLine($"Verified project and SQL boundaries for {modules.Length} modules, Platform, API, and Worker.");
return 0;

void CheckSql(string path, string owner, string sql, int firstLine, bool standalone = false, bool searchPathOnly = false)
{
    var tokens = Tokenize(sql);
    var text = SourceText.From(sql);
    for (var i = 0; i < tokens.Length; i++)
    {
        var schema = Word(tokens, i);
        var name = Word(tokens, i + 2);
        var previous = Word(tokens, i - 1);
        var next = Word(tokens, i + 1);
        var line = firstLine + text.Lines.GetLineFromPosition(tokens[i].Index).LineNumber;
        if ((schema is "search_path" or "schema" && (previous is "set" or "reset" ||
                previous is "local" or "session" && Word(tokens, i - 2) == "set")) ||
            (schema == "set_config" && next == "(" && Word(tokens, i + 2) is "'search_path'" or "'schema'"))
            Report(path, line, "Use qualified SQL names instead of changing search_path.");
        if (searchPathOnly)
            continue;

        var token = tokens[i];
        if (token.Groups["body"].Success)
        {
            if (previous == "execute")
            {
                var tagLength = token.Groups["tag"].Length;
                CheckSql(path, owner, token.Value[tagLength..^tagLength], line);
            }
            continue;
        }

        if (token.Groups["string"].Success)
        {
            var function = Word(tokens, i - 2);
            var cast = next == "::" ? name : next == "as" && function == "cast" ? name : "";
            if ((previous == "(" && function is "nextval" or "currval" or "setval" or "to_regclass" or
                    "to_regproc" or "to_regprocedure" or "to_regtype" or "pg_get_serial_sequence") ||
                cast.StartsWith("reg", StringComparison.Ordinal) || cast == "pg_catalog" && Word(tokens, i + 4).StartsWith("reg", StringComparison.Ordinal))
                CheckSql(path, owner, StringValue(tokens[i]), line);
            if (previous == "execute")
                CheckSql(path, owner, StringValue(tokens[i]), line);
            continue;
        }

        if (!schemas.Contains(schema) || schema == owner || next != "." || !IsIdentifier(tokens, i + 2))
            continue;
        var qualified = $"{schema}.{name}";
        if (standalone && tokens.Length == 3 && !relations.Contains(qualified))
            continue; // A bare event name, such as identity.verify_email, can also be a C# string.
        if (publicFunctions.Contains(qualified) && Word(tokens, i + 3) == "(" &&
            previous is not ("into" or "update" or "only" or "references" or "table" or "view" or "sequence"))
            continue;
        Report(path, line, $"{owner} cannot access {qualified}. Call a declared public function in {schema} instead.");
    }
}

void Report(string path, int line, string detail) =>
    diagnostics.Add($"{Path.GetRelativePath(root, path).Replace('\\', '/')}:{line}: {detail}");

Match[] Tokenize(string sql) => lexer.Matches(sql).Where(token =>
    !token.Value.StartsWith("--", StringComparison.Ordinal) && !token.Value.StartsWith("/*", StringComparison.Ordinal)).ToArray();

static string Word(Match[] tokens, int index) => index >= 0 && index < tokens.Length
    ? tokens[index].Value.Trim('"').ToLowerInvariant()
    : "";

static bool IsIdentifier(Match[] tokens, int index) => index < tokens.Length &&
    (tokens[index].Value[0] is '"' or '_' || char.IsAsciiLetter(tokens[index].Value[0]));

static string StringValue(Match token) => token.Value[(token.Value.IndexOf('\'') + 1)..^1].Replace("''", "'", StringComparison.Ordinal);

static bool IsStringCandidate(ExpressionSyntax expression) => expression is InterpolatedStringExpressionSyntax ||
    expression.IsKind(SyntaxKind.AddExpression) || expression.IsKind(SyntaxKind.StringLiteralExpression) ||
    expression.IsKind(SyntaxKind.Utf8StringLiteralExpression);

static int StringLine(SyntaxTree tree, ExpressionSyntax expression, int line)
{
    var token = expression.GetFirstToken();
    return token.Kind() is SyntaxKind.MultiLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken or
        SyntaxKind.InterpolatedMultiLineRawStringStartToken
        ? tree.GetLineSpan(token.Span).StartLinePosition.Line + 2
        : line;
}
