using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;

namespace Javbuddy.E2ETests.Flows;

/// <summary>app-shell.js's <c>javbuddyKeys</c>, which ModalShell, SlideOverDrawer, DropdownMenuButton and
/// ToolbarMenuButton use instead of a Blazor @onkeydown on the container, run in a real browser against plain elements
/// and a stand-in for the component's DotNetObjectReference: only the keys a container acts on reach .NET, and a dialog
/// with StopPropagation keeps its keys from the drawer it was opened over. bUnit can't run the script.</summary>
[Collection(E2ECollection.Name)]
public class EscapeKeysScriptTests(E2EFixture fixture)
{
    [Fact]
    public async Task OnlyEscapeAndCtrlEnterReachDotNet_AndAStoppingInnerContainerKeepsItsKeysFromTheOuterOne()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/");

        var calls = await page.EvaluateAsync<string[]>(
            """
            async () => {
                const { bindEscape, unbindEscape } = window.javbuddyKeys;
                const calls = [];
                const host = name => ({ invokeMethodAsync: (method, key) => { calls.push(`${name}:${method}:${key}`); return Promise.resolve(); } });
                const el = (parent, tag = 'div') => parent.appendChild(document.createElement(tag));
                const press = (target, key, ctrlKey = false) =>
                    target.dispatchEvent(new KeyboardEvent('keydown', { key, ctrlKey, bubbles: true }));

                // A drawer (Ctrl+Enter on) holding a field, a plain dialog and a dialog that stops propagation.
                const drawer = el(document.body);
                const field = el(drawer, 'input');
                const plain = el(drawer);
                const plainField = el(plain, 'input');
                const stopping = el(drawer);
                const stoppingField = el(stopping, 'input');
                bindEscape(drawer, host('drawer'), { ctrlEnter: true });
                bindEscape(plain, host('plain'), null);
                bindEscape(stopping, host('stopping'), { stopPropagation: true });

                // Typing reaches nobody; Escape and Ctrl+Enter do, plain Enter doesn't.
                for (const key of ['a', 'b', 'Enter', 'Tab']) press(field, key);
                calls.push('--typed');
                press(field, 'Escape');
                press(field, 'Enter', true);
                calls.push('--plain');
                // Without StopPropagation both layers hear Escape (as with Blazor handlers), and Ctrl+Enter
                // only goes to the container that asked for it.
                press(plainField, 'Escape');
                press(plainField, 'Enter', true);
                calls.push('--stopping');
                press(stoppingField, 'Escape');
                press(stoppingField, 'Enter', true);
                calls.push('--unbound');
                unbindEscape(drawer);
                press(field, 'Escape');
                const bound = 'escapeBound' in drawer.dataset;
                drawer.remove();
                calls.push(`bound:${bound}`);

                // An open menu in a dialog, not bound yet: its Escape waits for it, and isn't the dialog's.
                const dialog = el(document.body);
                bindEscape(dialog, host('dialog'), null);
                const menu = el(dialog);
                menu.dataset.escapeMenu = '';
                const entry = el(menu, 'button');
                press(entry, 'a');
                press(entry, 'Escape');
                press(entry, 'Escape');
                calls.push('--menu');
                bindEscape(menu, host('menu'), { stopPropagation: true });
                calls.push('--menu bound');
                press(entry, 'Escape');
                dialog.remove();
                return calls;
            }
            """);

        Assert.Equal(
            [
                "--typed",
                "drawer:HandleBoundKey:Escape",
                "drawer:HandleBoundKey:Ctrl+Enter",
                "--plain",
                "plain:HandleBoundKey:Escape",
                "drawer:HandleBoundKey:Escape",
                "drawer:HandleBoundKey:Ctrl+Enter",
                "--stopping",
                "stopping:HandleBoundKey:Escape",
                "--unbound",
                "bound:false",
                "--menu",
                "menu:HandleBoundKey:Escape",
                "--menu bound",
                "menu:HandleBoundKey:Escape",
            ],
            calls);
    }
}
