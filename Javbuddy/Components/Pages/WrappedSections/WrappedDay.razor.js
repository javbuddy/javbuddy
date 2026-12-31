// Held, so that a picture shown again is drawn at once instead of being asked for anew.
const pictures = new Map();

// Ends when the pictures can be drawn, or after `longest` milliseconds: a slow one comes in later then.
export async function preload(addresses, longest) {
    const ready = addresses.map(address => {
        let picture = pictures.get(address);
        if (!picture) {
            picture = new Image();
            picture.src = address;
            pictures.set(address, picture);
        }
        // One that is missing has a tile to show for it.
        return picture.decode().catch(() => { });
    });
    await Promise.race([Promise.all(ready), new Promise(resolve => setTimeout(resolve, longest))]);
}

export function release() {
    pictures.clear();
}
