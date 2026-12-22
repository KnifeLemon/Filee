// Lua scripts, CSS style sheets, DBML database schemas, Java source files, JavaServer Pages templates and React
// components (issues #388, #368, #854, #1176, #1789, #2233) become a PDF of their text, never run, compiled or
// translated.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;

namespace Filee.Engines.Tests;

public class ScriptTextTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData("site.css", "body { color: #1d9e75; }")]
    [InlineData("init.lua", "local greeting = \"hello\" print(greeting)")]
    [InlineData("shop.dbml", "Table customers { id integer [primary key] }")]
    [InlineData("Hello.java", "class Hello { }")]
    [InlineData("Blink.ino", "void setup() { pinMode(LED_BUILTIN, OUTPUT); }")]
    [InlineData("index.jsp", "<%@ page contentType=\"text/html\" %> <%= greeting %>")]
    [InlineData("App.jsx", "const App = () => <h1 className=\"title\">Hello</h1>;")]
    [InlineData("App.tsx", "const App = (): JSX.Element => <h1 className=\"title\">Hello</h1>;")]
    public async Task The_code_becomes_a_pdf_of_its_text(string name, string code)
    {
        var available = fx.Converters.Where(c => fx.Catalog.StatusOf(c).IsAvailable).Select(c => c.Id).ToHashSet();
        Assert.SkipUnless(available.Contains("rhwp") || available.Contains("libreoffice"), "neither rhwp nor LibreOffice is available");
        var path = Path.Combine(fx.NewFolder(), name);
        await File.WriteAllTextAsync(path, code, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var text = PdfDocumentReader.PlainText(PdfDocumentReader.ReadText(Assert.Single(job.Outputs)));
        Assert.Contains(code.Split(' ')[1], text);
    }

    [Fact]
    public async Task A_dbml_schema_becomes_text_as_it_was_written()
    {
        // #854: the schema is read as text; nothing turns it into SQL.
        const string schema = """
            Table customers {
              id integer [primary key]
            }

            Ref: orders.customer_id > customers.id
            """;
        var path = Path.Combine(fx.NewFolder(), "shop.dbml");
        await File.WriteAllTextAsync(path, schema, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "txt" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("shop.txt", Path.GetFileName(output));
        var text = await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(schema.ReplaceLineEndings(), text.ReplaceLineEndings().TrimEnd());
    }

    [Fact]
    public async Task A_java_file_becomes_text_as_it_was_written()
    {
        // #1176: the source is read as text; nothing compiles or runs it.
        const string source = """
            public class Hello {
                public static void main(String[] args) {
                    System.out.println("Hello");
                }
            }
            """;
        var path = Path.Combine(fx.NewFolder(), "Hello.java");
        await File.WriteAllTextAsync(path, source, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "txt" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("Hello.txt", Path.GetFileName(output));
        var text = await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(source.ReplaceLineEndings(), text.ReplaceLineEndings().TrimEnd());
    }

    [Fact]
    public async Task A_jsp_file_becomes_text_as_it_was_written()
    {
        // #1789: the page is read as source text; nothing compiles or runs it.
        const string source = """
            <%@ page contentType="text/html; charset=UTF-8" %>
            <html>
              <body><%= "Hello, " + request.getParameter("name") %></body>
            </html>
            """;
        var path = Path.Combine(fx.NewFolder(), "index.jsp");
        await File.WriteAllTextAsync(path, source, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "txt" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("index.txt", Path.GetFileName(output));
        var text = await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(source.ReplaceLineEndings(), text.ReplaceLineEndings().TrimEnd());
    }

    [Fact]
    public async Task A_jsx_file_becomes_text_as_it_was_written()
    {
        // #2233: the component is read as source text; nothing compiles, runs or renders it.
        const string source = """
            import { useState } from "react";

            // Quotes arrive as they are: "double", 'single' and the apostrophe in don't.
            export default function Greeting({ name }) {
              const [count, setCount] = useState(0);
              return (
                <div className="greeting" title='Say "hi"'>
                  <h1>Hello, {name}!</h1>
                  <p>Déjà vu, 日本語, 中文, 한국어</p>
                  <button onClick={() => setCount(count + 1)}>{count} clicks</button>
                </div>
              );
            }
            """;
        var path = Path.Combine(fx.NewFolder(), "Greeting.jsx");
        await File.WriteAllTextAsync(path, source, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "txt" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("Greeting.txt", Path.GetFileName(output));
        var text = await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(source.ReplaceLineEndings(), text.ReplaceLineEndings().TrimEnd());

        // Named one by one too, so a failure says which part of the component was lost.
        Assert.Contains("export default function Greeting({ name })", text);
        Assert.Contains("<h1>Hello, {name}!</h1>", text);
        Assert.Contains("title='Say \"hi\"'", text);
        Assert.Contains("<button onClick={() => setCount(count + 1)}>{count} clicks</button>", text);
        Assert.Contains("Déjà vu, 日本語, 中文, 한국어", text);
    }

    [Fact]
    public async Task A_tsx_file_becomes_text_as_it_was_written()
    {
        // Like .jsx (#2233): the component is read as source text; nothing compiles, runs or renders it. The type
        // annotations and generics are what a .jsx file never holds, so they are named one by one below.
        const string source = """
            import { useState } from "react";

            interface GreetingProps {
              name: string;
              items?: Array<Record<string, number>>;
            }

            // Quotes arrive as they are: "double", 'single' and the apostrophe in don't.
            export default function Greeting({ name }: GreetingProps): JSX.Element {
              const [count, setCount] = useState<number>(0);
              return (
                <div className="greeting" title='Say "hi"'>
                  <h1>Hello, {name}!</h1>
                  <p>Déjà vu, 日本語, 中文, 한국어</p>
                  <button onClick={() => setCount((c: number) => c + 1)}>{count} clicks</button>
                </div>
              );
            }
            """;
        var path = Path.Combine(fx.NewFolder(), "Greeting.tsx");
        await File.WriteAllTextAsync(path, source, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "txt" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("Greeting.txt", Path.GetFileName(output));
        var text = await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(source.ReplaceLineEndings(), text.ReplaceLineEndings().TrimEnd());

        // Named one by one too, so a failure says which part of the component was lost.
        Assert.Contains("interface GreetingProps {", text);
        Assert.Contains("items?: Array<Record<string, number>>;", text);
        Assert.Contains("export default function Greeting({ name }: GreetingProps): JSX.Element", text);
        Assert.Contains("useState<number>(0)", text);
        Assert.Contains("<h1>Hello, {name}!</h1>", text);
        Assert.Contains("title='Say \"hi\"'", text);
        Assert.Contains("setCount((c: number) => c + 1)", text);
        Assert.Contains("Déjà vu, 日本語, 中文, 한국어", text);
    }
}
