using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Components.Shared;

public class UnsavedInputTests
{
    private sealed class Form
    {
        public string? Name { get; set; }
        public int Days { get; set; }
        public string? ApiKey { get; set; }
        public List<string> Rows { get; set; } = [];
        public Dictionary<string, Form> Nested { get; set; } = [];
    }

    /// <summary>One circuit with a form on it.</summary>
    private sealed class Circuit : IDisposable
    {
        private readonly BunitContext context = new();
        private readonly Func<Task<CircuitSnapshot>> pause;

        public UnsavedInput<Form> Input { get; }
        public Form? Shown { get; private set; }

        public Circuit(CircuitSnapshot? from = null, bool resumed = true, string[]? fields = null)
        {
            pause = (from ?? new()).Start(context, resumed);
            Input = new(context.Services, "form", () => Shown, fields);
        }

        public Form Load(Form saved) => Shown = Input.Load(saved);

        public Task<CircuitSnapshot> PauseAsync() => pause();

        public void Dispose()
        {
            Input.Dispose();
            context.Dispose();
        }
    }

    private static async Task<CircuitSnapshot> EditedAsync(Action<Form> edit, Form? saved = null, string[]? fields = null)
    {
        using var circuit = new Circuit(resumed: false, fields: fields);
        circuit.Load(saved ?? new Form { Name = "saved", Days = 1 });
        edit(circuit.Shown!);
        return await circuit.PauseAsync();
    }

    [Fact]
    public async Task AResumedCircuit_PutsTheEditsOverWhatIsSavedNow_Once()
    {
        var snapshot = await EditedAsync(f => f.Name = "typed");
        using var circuit = new Circuit(snapshot);

        var shown = circuit.Load(new Form { Name = "changed", Days = 2 });

        Assert.Equal(("typed", 2), (shown.Name, shown.Days));
        // A later load (after a save, say) shows what is saved.
        Assert.Equal("reloaded", circuit.Load(new Form { Name = "reloaded" }).Name);
    }

    [Fact]
    public async Task AnOrdinaryVisit_ShowsWhatIsSaved()
    {
        var snapshot = await EditedAsync(f => f.Name = "typed");
        using var circuit = new Circuit(snapshot, resumed: false);
        var saved = new Form { Name = "saved" };

        Assert.Same(saved, circuit.Load(saved));
    }

    [Fact]
    public async Task WithoutEdits_OrAfterSavingThem_NothingIsKept()
    {
        Assert.Equal("", (await EditedAsync(_ => { })).Text);

        using var circuit = new Circuit(resumed: false);
        circuit.Load(new Form { Name = "saved" }).Name = "typed";
        circuit.Input.MarkSaved();
        Assert.Equal("", (await circuit.PauseAsync()).Text);
    }

    [Fact]
    public async Task ASecondDisconnect_KeepsTheEdits_BeforeAndAfterTheFormHasLoaded()
    {
        var snapshot = await EditedAsync(f => f.Name = "typed");
        using (var stillLoading = new Circuit(snapshot)) snapshot = await stillLoading.PauseAsync();
        using (var loaded = new Circuit(snapshot))
        {
            loaded.Load(new Form { Name = "changed" }).Days = 5;
            snapshot = await loaded.PauseAsync();
        }
        using var circuit = new Circuit(snapshot);

        var shown = circuit.Load(new Form { Name = "saved" });

        Assert.Equal(("typed", 5), (shown.Name, shown.Days));
    }

    [Fact]
    public async Task ANestedEntryIsAFieldOfItsOwn_AListIsOne_AndAnEmptiedFieldStaysEmpty()
    {
        static Form Saved(string other) => new() { Name = "saved", Rows = ["a", "b"], Nested = { ["1"] = new() { Name = "one", Days = 1 }, ["2"] = new() { Name = other } } };
        var snapshot = await EditedAsync(f =>
        {
            f.Name = null;
            f.Rows.RemoveAt(0);
            f.Nested["1"].Name = "typed";
        }, Saved("two"));
        using var circuit = new Circuit(snapshot);
        var now = Saved("changed");
        now.Nested["1"].Days = 9;

        var shown = circuit.Load(now);

        Assert.Null(shown.Name);
        Assert.Equal(["b"], shown.Rows);
        Assert.Equal(("typed", 9), (shown.Nested["1"].Name, shown.Nested["1"].Days));
        Assert.Equal("changed", shown.Nested["2"].Name);
    }

    [Fact]
    public async Task OnlyEditedFieldsOnTheList_ReachTheSnapshot()
    {
        var snapshot = await EditedAsync(f => (f.Name, f.ApiKey) = ("typed", "typed-key"), new Form { Name = "saved", ApiKey = "saved-key" }, [nameof(Form.Name)]);

        Assert.Equal("""form: {"name":"typed"}""", snapshot.Text);
    }

    [Fact]
    public async Task DroppedInput_IsNotPutOverTheNextValues()
    {
        var snapshot = await EditedAsync(f => f.Name = "typed");
        using var circuit = new Circuit(snapshot);

        circuit.Input.Drop();

        Assert.Equal("other", circuit.Load(new Form { Name = "other" }).Name);
    }

    [Fact]
    public void InputOfAnotherShape_FromAnOlderBuild_IsIgnored()
    {
        using var circuit = new Circuit(CircuitSnapshot.Of(("form", new { days = "soon" })));
        Assert.Equal(3, circuit.Load(new Form { Days = 3 }).Days);

        using var list = new Circuit(CircuitSnapshot.Of(("form", new[] { 1 })));
        Assert.Equal(3, list.Load(new Form { Days = 3 }).Days);
    }

    [Fact]
    public void WithoutPersistentState_ItShowsWhatIsSaved()
    {
        using var input = new UnsavedInput<Form>(new ServiceCollection().BuildServiceProvider(), "form", () => null);
        var saved = new Form();

        Assert.Same(saved, input.Load(saved));
    }
}
