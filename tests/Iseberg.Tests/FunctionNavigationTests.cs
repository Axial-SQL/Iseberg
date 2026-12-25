using Iseberg.Core;
using Xunit;

namespace Iseberg.Tests;

public sealed class FunctionNavigationTests
{
    [Fact]
    public void FunctionListKeepsNestedDefinitionsFiltersAndDuplicateNamesInSourceOrder()
    {
        const string inner = "function Write-Step([string]$name) { $name }";
        const string outer = "function script:Invoke-Deploy {\r\n    " + inner + "\r\n}";
        const string filter = "filter Select-Step { $_ }";
        const string last = "function Write-Step {}";
        const string text = "# Deploy\r\n" + outer + "\r\n" + filter + "\r\n" + last;
        var analysis = EditorAnalysis.Analyze(text);

        Assert.Empty(analysis.Errors);
        Assert.Equal(new[]
        {
            Expected("script:Invoke-Deploy", outer, 2),
            Expected("Write-Step", inner, 3),
            Expected("Select-Step", filter, 5),
            Expected("Write-Step", last, 6)
        }, analysis.Functions);

        static ScriptFunction Expected(string name, string declaration, int line)
        {
            var start = text.IndexOf(declaration, StringComparison.Ordinal);
            return new(name, start, start + declaration.Length, line);
        }
    }

    [Fact]
    public void FunctionListIgnoresCommentsStringsAndClassMethods()
    {
        const string text = """
            # function Fake {}
            <# filter Ignore {} #>
            'function NotCode {}'
            class Worker { [void] Execute() {} }
            """;
        var analysis = EditorAnalysis.Analyze(text);
        Assert.Empty(analysis.Errors);
        Assert.Empty(analysis.Functions);
    }

    [Fact]
    public void ExistingFunctionsRemainNavigableWhileEditingAnIncompleteStatement()
    {
        const string text = "function Start-ServiceSafe {}\nif (";
        var analysis = EditorAnalysis.Analyze(text);
        Assert.NotEmpty(analysis.Errors);
        Assert.Equal("Start-ServiceSafe", Assert.Single(analysis.Functions).Name);
    }
}
