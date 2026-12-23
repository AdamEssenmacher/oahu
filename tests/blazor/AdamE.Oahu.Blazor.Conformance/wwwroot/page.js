// What the app's C# imports, in Page.cs.
globalThis.conformance = {
    query: () => location.search,

    setText: (id, text) => { document.getElementById(id).textContent = text; },

    // Keeps a C# callback for the driver to call as conformance.callback().
    keepCallback: callback => { globalThis.conformance.callback = callback; },

    // Calls `change` from a browser task with no C# on its stack. Answers what `heard` says inside that call's task, in
    // the microtasks after it, and in a later task, which it waits for.
    turn: async (change, heard) => {
        const task = () => new Promise(resolve => setTimeout(resolve));
        await task();
        change();
        const inside = heard();
        for (let i = 0; i < 10; i++)
            await Promise.resolve();
        const microtasks = heard();
        const end = performance.now() + 5000;
        while (heard() === 0 && performance.now() < end)
            await task();
        return `${inside} in the change's task, ${microtasks} in its microtasks, ${heard()} in a later task`;
    },
};
