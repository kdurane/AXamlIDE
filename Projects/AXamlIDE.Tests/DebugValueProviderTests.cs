using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AXamlIDE.Services.Debugging;

namespace AXamlIDE.Tests;

public class DebugValueProviderTests
{
    /// <summary>Canned DAP answers, shaped like netcoredbg's (see the probe notes in the plan).</summary>
    private sealed class FakeDebugger : IDebugEvaluator
    {
        public Dictionary<int, List<DebugVariable>> Children { get; } = [];
        public Dictionary<string, DebugVariable> Values { get; } = [];
        public List<DebugVariable> Locals { get; } = [];
        public List<string> Evaluated { get; } = [];

        public Task<IReadOnlyList<DebugVariable>> GetLocalsAsync(int frameId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DebugVariable>>(Locals);

        public Task<IReadOnlyList<DebugVariable>> GetVariablesAsync(int variablesReference, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DebugVariable>>(
                [.. Children.GetValueOrDefault(variablesReference, []).Select(child => child with { Container = variablesReference })]);

        public Task<DebugEvaluation> EvaluateAsync(int frameId, string expression, string context, CancellationToken ct = default)
        {
            Evaluated.Add(expression);
            return Task.FromResult(Values.TryGetValue(expression, out var value)
                ? new DebugEvaluation(value, null)
                : new DebugEvaluation(null, $"The name '{expression}' does not exist in the current context"));
        }

        public Task<DebugEvaluation> SetExpressionAsync(int frameId, string expression, string value, CancellationToken ct = default)
        {
            Requests.Add($"setExpression {expression} = {value}");
            Values[expression] = new DebugVariable(expression, value, "int", 0, expression);
            return Task.FromResult(new DebugEvaluation(Values[expression], null));
        }

        /// <summary>The edits asked for, in order: "setExpression x = 1", "setVariable 2 Name = 1".</summary>
        public List<string> Requests { get; } = [];

        /// <summary>Rows setVariable refuses (as SharpDbg refuses a type proxy's members), with the message.</summary>
        public Dictionary<string, string> RefusedRows { get; } = [];

        public bool SetsExpressions { get; init; } = true;

        public bool SetsVariables { get; init; }

        public Task<DebugEvaluation> SetVariableAsync(int container, string name, string value, CancellationToken ct = default)
        {
            Requests.Add($"setVariable {container} {name} = {value}");
            return Task.FromResult(RefusedRows.TryGetValue(name, out var refusal)
                ? new DebugEvaluation(null, refusal)
                : new DebugEvaluation(new DebugVariable(name, value, "int", 0), null));
        }

        public IReadOnlyCollection<string> LoadedModules => [];

        public int? ProcessId => null;

        /// <summary>Answer like SharpDbg (values already shown as VS shows them) rather than netcoredbg.</summary>
        public bool FormatsValues { get; init; }

        public void Value(string expression, string value, string type = "int", int reference = 0)
            => Values[expression] = new DebugVariable(expression, value, type, reference, expression);
    }

    private static DebugVariable Var(string name, string value, string type, int reference = 0, string? evaluateName = null)
        => new(name, value, type, reference, evaluateName);

    [Fact]
    public async Task A_table_opens_an_adapters_item_ranges_so_each_item_is_a_row()
    {
        // SharpDbg past 100 items: [0..99], [100..199], ... then Raw View. Each range was taken as a row with its items
        // as columns (200,000 columns for a big list: gigabytes).
        var debugger = new FakeDebugger { FormatsValues = true };
        debugger.Locals.Add(Var("people", "Count = 150", "System.Collections.Generic.List<Person>", 1, "people"));
        debugger.Children[1] = [Var("[0..99]", "", "", 2, "[0..99]"), Var("[100..149]", "", "", 3, "[100..149]"), Var("Raw View", "", "", 4, "Raw View")];
        debugger.Children[2] = [.. Enumerable.Range(0, 100).Select(i => Var($"[{i}]", $"P{i}", "Person", 100 + i, $"[{i}]"))];
        debugger.Children[3] = [.. Enumerable.Range(100, 50).Select(i => Var($"[{i}]", $"P{i}", "Person", 100 + i, $"[{i}]"))];
        foreach (var i in Enumerable.Range(0, 150))
            debugger.Children[100 + i] = [Var("Id", $"{i}", "int", 0, "Id"), Var("Name", $"\"P{i}\"", "string", 0, "Name")];
        var provider = new DebugValueProvider(debugger, frameId: 1);

        var table = await provider.TableAsync((await provider.LocalsAsync())[0]);

        Assert.Equal(["Index", "Id", "Name"], table.Columns);
        Assert.Equal(150, table.Rows.Count);
        Assert.Equal(["[149]", "149", "\"P149\""], table.Rows[149]);
    }

    [Fact]
    public async Task An_adapter_that_formats_values_is_taken_as_it_comes_with_expressions_built_from_the_parent()
    {
        // SharpDbg: DebuggerDisplay applied, type proxies as children, a Raw View row, child names only as evaluateName.
        var debugger = new FakeDebugger { FormatsValues = true };
        debugger.Locals.Add(Var("person", "\"Ada\" (36)", "Person", 1, "person"));
        debugger.Locals.Add(Var("ages", "Count = 2", "System.Collections.Generic.Dictionary<string, int>", 2, "ages"));
        debugger.Locals.Add(Var("set", "Count = 1", "System.Collections.Generic.HashSet<int>", 3, "set"));
        debugger.Children[1] = [Var("Name", "\"Ada\"", "string", 0, "Name"), Var("Age", "36", "int", 0, "Age")];
        debugger.Children[2] =
        [
            Var("[0]", "[\"Ada\"] = 36", "System.Collections.Generic.DebugViewDictionaryItem<string, int>", 4, "[0]"),
            Var("Raw View", "", "", 5, "Raw View"),
        ];
        debugger.Children[3] = [Var("[0]", "7", "int", 0, "[0]")];
        var provider = new DebugValueProvider(debugger, frameId: 1);

        var locals = await provider.LocalsAsync();
        Assert.Empty(debugger.Evaluated);                        // nothing re-worked: no ToString, Count or DebuggerDisplay
        Assert.Equal("\"Ada\" (36)", locals[0].Display);
        Assert.Equal(DebugValueKind.Collection, locals[1].Kind);
        Assert.Equal(2, locals[1].Count);

        var members = await provider.ChildrenAsync(locals[0]);
        Assert.Equal(["person.Name", "person.Age"], members.Select(member => member.Expression));

        var entries = await provider.ChildrenAsync(locals[1]);
        Assert.Equal("[\"Ada\"]", entries[0].Name);           // VS names a dictionary entry by its key
        Assert.Equal("36", entries[0].Display);
        Assert.Equal("ages[\"Ada\"]", entries[0].Expression);
        Assert.Equal(DebugValueKind.Group, entries[1].Kind);     // the Raw View
        Assert.Null(entries[1].Expression);

        var items = await provider.ItemsAsync(locals[1], 10);    // the visualizer: items only
        Assert.Single(items);

        var setItems = await provider.ChildrenAsync(locals[2]);
        Assert.Null(setItems[0].Expression);                     // a HashSet has no indexer to write set[0] with
    }

    [Fact]
    public async Task Objects_show_their_ToString_override_and_hide_noise()
    {
        var debugger = new FakeDebugger();
        debugger.Locals.Add(Var("person", "{Person}", "Person", 1, "person"));
        debugger.Locals.Add(Var("plain", "{Thing}", "MyApp.Thing", 2, "plain"));
        debugger.Value("person.ToString()", "\"Person Ada\"", "string");
        debugger.Value("plain.ToString()", "\"MyApp.Thing\"", "string");
        debugger.Children[1] =
        [
            Var("Name", "\"Ada\"", "string", 0, "person.Name"),
            Var("Age", "36", "int", 0, "person.Age"),
            Var("System.Collections.IList.IsReadOnly", "false", "bool"),
            Var("Item", "{System.Reflection.TargetParameterCountException}", "System.Reflection.TargetParameterCountException", 9),
            Var("Static members", "", "", 3, "Person"),
        ];
        var provider = new DebugValueProvider(debugger, frameId: 1);

        var locals = await provider.LocalsAsync();
        Assert.Equal("{Person Ada}", locals[0].Display);
        Assert.Equal("{Thing}", locals[1].Display);   // not overridden: the adapter's text

        var members = await provider.ChildrenAsync(locals[0]);
        Assert.Equal(["Name", "Age", "Static members"], members.Select(member => member.Name));
        Assert.Equal(DebugValueKind.Text, members[0].Kind);
        Assert.Equal("person.Age", members[1].Expression);
        Assert.Equal(DebugValueKind.Group, members[2].Kind);
    }

    [Fact]
    public async Task A_list_shows_count_and_only_its_items()
    {
        var debugger = new FakeDebugger();
        debugger.Value("people", "{System.Collections.Generic.List<int>}", "System.Collections.Generic.List<int>", 1);
        debugger.Value("people.Count", "2");
        debugger.Children[1] =
        [
            Var("_items", "{int[4]}", "int[]", 2, "people._items"),
            Var("_size", "2", "int"),
            Var("Count", "2", "int"),
        ];
        debugger.Children[2] = [Var("[0]", "7", "int"), Var("[1]", "8", "int"), Var("[2]", "0", "int"), Var("[3]", "0", "int")];
        var provider = new DebugValueProvider(debugger, 1);

        var list = await provider.EvaluateAsync("people", "hover");
        Assert.Equal("Count = 2", list.Display);
        Assert.Equal(DebugValueKind.Collection, list.Kind);

        var items = await provider.ChildrenAsync(list);
        Assert.Equal(["[0]", "[1]", "Raw View"], items.Select(item => item.Name));
        Assert.Equal("people[1]", items[1].Expression);
        Assert.Equal("8", items[1].Display);
    }

    [Fact]
    public async Task A_dictionary_lists_used_entries_by_key()
    {
        var debugger = new FakeDebugger();
        debugger.Value("ages", "{Dictionary}", "System.Collections.Generic.Dictionary<string, int>", 1);
        debugger.Value("ages.Count", "2");
        debugger.Children[1] = [Var("_entries", "{Entry[3]}", "Entry[]", 2), Var("_count", "3", "int"), Var("_freeCount", "1", "int")];
        debugger.Children[2] = [Var("[0]", "{Entry}", "Entry", 10), Var("[1]", "{Entry}", "Entry", 11), Var("[2]", "{Entry}", "Entry", 12)];
        debugger.Children[10] = [Var("next", "-1", "int"), Var("key", "\"Ada\"", "string"), Var("value", "36", "int")];
        debugger.Children[11] = [Var("next", "-3", "int"), Var("key", "null", "string"), Var("value", "0", "int")];   // freed
        debugger.Children[12] = [Var("next", "0", "int"), Var("key", "\"Bob\"", "string"), Var("value", "40", "int")];
        var provider = new DebugValueProvider(debugger, 1);

        var items = await provider.ChildrenAsync(await provider.EvaluateAsync("ages", "hover"));
        Assert.Equal(["[\"Ada\"]", "[\"Bob\"]", "Raw View"], items.Select(item => item.Name));
        Assert.Equal("ages[\"Bob\"]", items[1].Expression);
        Assert.Equal("40", items[1].Display);
    }

    [Fact]
    public async Task Framework_private_fields_go_under_non_public_members()
    {
        var debugger = new FakeDebugger();
        debugger.Value("when", "{System.DateTime}", "System.DateTime", 1);
        debugger.Value("when.ToString()", "\"19/10/2026 14:30:00\"", "string");
        debugger.Children[1] = [Var("_dateData", "1", "ulong"), Var("Day", "19", "int"), Var("Hour", "14", "int")];
        var provider = new DebugValueProvider(debugger, 1);

        var when = await provider.EvaluateAsync("when", "hover");
        Assert.Equal("{19/10/2026 14:30:00}", when.Display);
        var members = await provider.ChildrenAsync(when);
        Assert.Equal(["Day", "Hour", "Non-Public members"], members.Select(member => member.Name));
        Assert.Equal(["_dateData"], (await provider.ChildrenAsync(members[2])).Select(member => member.Name));
    }

    [Fact]
    public async Task Long_arrays_stop_with_a_more_row()
    {
        var debugger = new FakeDebugger();
        debugger.Value("big", "{int[1500]}", "int[]", 1);
        debugger.Children[1] = Enumerable.Range(0, 1500).Select(i => Var($"[{i}]", i.ToString(), "int")).ToList();
        var provider = new DebugValueProvider(debugger, 1);

        var big = await provider.EvaluateAsync("big", "hover");
        Assert.Equal(1500, big.Count);
        var items = await provider.ChildrenAsync(big);
        Assert.Equal(DebugValueProvider.MaxChildren + 1, items.Count);
        Assert.Equal(DebugValueKind.More, items[^1].Kind);
        Assert.Equal("big[999]", items[999].Expression);
    }

    [Fact]
    public async Task Tables_lay_out_objects_values_and_grids()
    {
        var debugger = new FakeDebugger();
        debugger.Value("numbers", "{int[2]}", "int[]", 1);
        debugger.Children[1] = [Var("[0]", "1", "int"), Var("[1]", "2", "int")];
        debugger.Value("grid", "{int[2, 2]}", "int[,]", 2);
        debugger.Children[2] = [Var("[0, 0]", "1", "int"), Var("[0, 1]", "2", "int"), Var("[1, 0]", "3", "int"), Var("[1, 1]", "4", "int")];
        debugger.Value("people", "{Person[2]}", "Person[]", 3);
        debugger.Children[3] = [Var("[0]", "{Person}", "Person", 4), Var("[1]", "{Person}", "Person", 5)];
        debugger.Children[4] = [Var("Name", "\"Ada\"", "string"), Var("Age", "36", "int")];
        debugger.Children[5] = [Var("Name", "\"Bob\"", "string"), Var("Age", "40", "int"), Var("Email", "\"b@x\"", "string")];
        var provider = new DebugValueProvider(debugger, 1);

        var values = await provider.TableAsync(await provider.EvaluateAsync("numbers", "hover"));
        Assert.Equal(["Index", "Value"], values.Columns);
        Assert.Equal(["[1]", "2"], values.Rows[1]);

        var grid = await provider.TableAsync(await provider.EvaluateAsync("grid", "hover"));
        Assert.Equal(["", "[0]", "[1]"], grid.Columns);
        Assert.Equal(["[1]", "3", "4"], grid.Rows[1]);

        var people = await provider.TableAsync(await provider.EvaluateAsync("people", "hover"));
        Assert.Equal(["Index", "Name", "Age", "Email"], people.Columns);
        Assert.Equal(["[0]", "\"Ada\"", "36", ""], people.Rows[0]);
        Assert.Equal(["[1]", "\"Bob\"", "40", "\"b@x\""], people.Rows[1]);
    }

    [Fact]
    public async Task Debugger_display_formats_members()
    {
        var provider = new DebugValueProvider(new FakeDebugger
        {
            Values =
            {
                ["home.City"] = new DebugVariable("home.City", "\"London\"", "string", 0),
                ["home.Street"] = new DebugVariable("home.Street", "\"1 Main St\"", "string", 0),
            }
        }, 1);
        Assert.Equal("London, \"1 Main St\"", await provider.FormatDisplayAsync("{City,nq}, {Street}", "home", default));
        Assert.Null(await provider.FormatDisplayAsync("{City + Street}", "home", default));
    }

    [Fact]
    public async Task Errors_and_edits()
    {
        var debugger = new FakeDebugger();
        debugger.Value("total", "32");
        var provider = new DebugValueProvider(debugger, 1);

        var missing = await provider.EvaluateAsync("nope", "watch");
        Assert.Equal(DebugValueKind.Error, missing.Kind);
        Assert.Contains("does not exist", missing.Display);

        var total = await provider.EvaluateAsync("total", "watch");
        Assert.True(total.CanEdit);
        Assert.Equal("99", (await provider.SetValueAsync(total, "99")).Display);
    }

    [Fact]
    public async Task Without_setExpression_an_edit_sets_the_row_with_setVariable()
    {
        // SharpDbg: Locals come in a scope (container 7); its HashSet items have no expression at all.
        var debugger = new FakeDebugger { FormatsValues = true, SetsExpressions = false, SetsVariables = true };
        debugger.Children[7] = [Var("total", "32", "int", 0, "total")];
        debugger.Locals.AddRange(await debugger.GetVariablesAsync(7));
        debugger.Value("total", "32");
        debugger.Children[9] = [Var("[0]", "5", "int")];
        var provider = new DebugValueProvider(debugger, 1);

        var total = (await provider.LocalsAsync())[0];
        Assert.Equal(7, total.Container);
        debugger.Value("total", "99");   // what the debuggee holds after the edit
        Assert.Equal("99", (await provider.SetValueAsync(total, "99")).Display);

        var item = provider.Classify((await debugger.GetVariablesAsync(9))[0], expression: null);
        Assert.True(item.CanEdit);
        var edited = await provider.SetValueAsync(item, "6");
        Assert.Equal("6", edited.Display);
        Assert.Equal(["setVariable 7 total = 99", "setVariable 9 [0] = 6"], debugger.Requests);
    }

    [Fact]
    public async Task A_refused_setVariable_falls_back_to_assigning_the_expression()
    {
        var debugger = new FakeDebugger { FormatsValues = true, SetsExpressions = false, SetsVariables = true };
        debugger.Children[3] = [Var("Value", "1", "int")];
        debugger.Value("entry.Value", "2");
        debugger.RefusedRows["Value"] = "The members of a debugger type proxy cannot be set";
        var provider = new DebugValueProvider(debugger, 1);

        var value = provider.Classify((await debugger.GetVariablesAsync(3))[0], expression: "entry.Value");
        Assert.Equal("2", (await provider.SetValueAsync(value, "2")).Display);
        Assert.Equal(["setVariable 3 Value = 2", "setExpression entry.Value = 2"], debugger.Requests);

        // No expression to fall back on (a HashSet item): the adapter's reason is shown.
        debugger.Children[5] = [Var("[0]", "1", "int")];
        debugger.RefusedRows["[0]"] = "The members of a debugger type proxy cannot be set";
        var orphan = provider.Classify((await debugger.GetVariablesAsync(5))[0], expression: null);
        var failed = await provider.SetValueAsync(orphan, "3");
        Assert.Equal(DebugValueKind.Error, failed.Kind);
        Assert.Contains("type proxy", failed.Display);
    }

    [Fact]
    public async Task With_setExpression_an_edit_assigns_the_expression_as_before()
    {
        // netcoredbg has both: VS Code's choice, setExpression when there's an expression.
        var debugger = new FakeDebugger { SetsVariables = true };
        debugger.Children[4] = [Var("count", "1", "int", 0, "count")];
        debugger.Value("count", "1");
        var provider = new DebugValueProvider(debugger, 1);

        var count = provider.Classify((await debugger.GetVariablesAsync(4))[0]);
        await provider.SetValueAsync(count, "5");
        Assert.Equal(["setExpression count = 5"], debugger.Requests);
    }

    [Fact]
    public async Task Enumerables_get_a_results_view_that_enumerates_when_expanded()
    {
        var debugger = new FakeDebugger();
        debugger.Value("query", "{SelectIterator}", "System.Linq.Enumerable.SelectIterator<int, int>", 1);
        debugger.Children[1] = [Var("_source", "{int[2]}", "int[]", 2)];
        debugger.Value("query.GetType().GetInterface(\"IEnumerable`1\")", "{System.RuntimeType}", "System.RuntimeType", 5);
        debugger.Value("query.ToArray()", "{int[2]}", "int[]", 3);
        debugger.Children[3] = [Var("[0]", "2", "int"), Var("[1]", "4", "int")];
        var provider = new DebugValueProvider(debugger, 1);

        var members = await provider.ChildrenAsync(await provider.EvaluateAsync("query", "hover"));
        var results = members[^1];
        Assert.Equal("Results View", results.Name);
        Assert.True(results.CanVisualize);
        Assert.DoesNotContain("query.ToArray()", debugger.Evaluated);   // not until it's expanded

        var items = await provider.ChildrenAsync(results);
        Assert.Equal(["2", "4"], items.Select(item => item.Display));
        Assert.Equal("query.ToArray()[1]", items[1].Expression);
    }

    [Theory]
    [InlineData("Person Ada", "Person", true)]
    [InlineData("Person", "Person", false)]
    [InlineData("MyApp.Person", "MyApp.Person", false)]
    [InlineData("System.Collections.Generic.List`1[Person]", "System.Collections.Generic.List<Person>", false)]
    [InlineData("Outer+Inner", "Outer.Inner", false)]
    [InlineData("Person { Name = Ada }", "Person", true)]
    public void ToString_override_detection(string toString, string type, bool overridden)
        => Assert.Equal(overridden, DebugValueProvider.IsOverridden(toString, type));

    [Theory]
    [InlineData("\"a\\nb\"", "a\nb")]
    [InlineData("\"say \\\"hi\\\"\"", "say \"hi\"")]
    [InlineData("\"\\u0041\"", "A")]
    [InlineData("42", null)]
    public void Unquote(string display, string? text) => Assert.Equal(text, DebugValueProvider.Unquote(display));

    [Theory]
    [InlineData("        var city = person.Home.City;", "City", "person.Home.City")]
    [InlineData("        var city = person.Home.City;", "Home", "person.Home")]
    [InlineData("        var city = person.Home.City;", "person", "person")]
    [InlineData("        Console.WriteLine(this.total);", "total", "this.total")]
    [InlineData("        var n = people[i + 1].Name;", "Name", "people[i + 1].Name")]
    [InlineData("        var n = people?.Count;", "Count", "people.Count")]
    [InlineData("        var n = Get().Name;", "Name", null)]
    [InlineData("        person.Describe();", "Describe", null)]
    [InlineData("        var city = person.Home.City;", "var", null)]
    [InlineData("        return 42;", "42", null)]
    public void Expression_under_the_mouse(string line, string hovered, string? expected)
    {
        var column = line.IndexOf(hovered) + 1;
        Assert.Equal(expected, DebugExpressionLocator.Find(line, column)?.Expression);
    }
}
