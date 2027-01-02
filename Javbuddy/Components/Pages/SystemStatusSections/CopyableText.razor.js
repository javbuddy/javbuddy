// Copies `source`'s text when `button` is clicked, and says so for a moment: on the button (an icon turns into a
// check mark of the same size, so nothing around it moves), and in `status` for screen
// readers, which don't announce a change inside a button.
const FEEDBACK_MS = 2000;

const select = source => {
    const selection = getSelection();
    selection.removeAllRanges();
    selection.selectAllChildren(source);
    return selection;
};

// navigator.clipboard exists only over HTTPS and on localhost, so not on http://192.168.x.x, where the old command still
// works. If neither does, the text stays selected, ready for the user's own copy.
async function copy(source) {
    if (navigator.clipboard) {
        try {
            await navigator.clipboard.writeText(source.textContent);
            return true;
        } catch {
            // Not allowed: try the old way.
        }
    }
    const selection = select(source);
    if (!document.execCommand('copy')) return false;
    selection.removeAllRanges();
    return true;
}

export function bind(button, source, status) {
    // The page was left while this call was on its way.
    if (!button) return { unbind() { } };
    const original = [...button.childNodes]; // "Copy" or an icon
    const hasIcon = button.querySelector('.copyable-text-icon') !== null;
    let timer;
    const reset = () => {
        button.replaceChildren(...original);
        delete button.dataset.copied;
        status.textContent = '';
    };
    const onClick = async () => {
        const copied = await copy(source);
        clearTimeout(timer);
        reset();
        status.textContent = copied ? 'Copied' : 'Selected';
        if (copied && hasIcon) button.dataset.copied = '';
        else button.textContent = status.textContent;
        timer = setTimeout(reset, FEEDBACK_MS);
    };
    button.addEventListener('click', onClick);
    return {
        unbind() {
            clearTimeout(timer);
            button.removeEventListener('click', onClick);
        },
    };
}
