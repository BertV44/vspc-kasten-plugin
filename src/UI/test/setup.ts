export {};

// What jsdom lacks and the UI kit uses. Plain tests run in node, where there is no window.
if (typeof window !== 'undefined') {
    await import('@testing-library/jest-dom/vitest');
    // waitFor gives up after 1 s by default: too short when the machine is busy (a flake under load).
    const { configure } = await import('@testing-library/react');
    configure({ asyncUtilTimeout: 5000 });

    class NoopObserver {
        observe() {}
        unobserve() {}
        disconnect() {}
        takeRecords() {
            return [];
        }
    }

    const scope = globalThis as unknown as Record<string, unknown>;
    scope.ResizeObserver ??= NoopObserver;
    scope.IntersectionObserver ??= NoopObserver;
    scope.CSS ??= { supports: () => false };
    window.matchMedia ??= (query: string) => ({
        matches: false,
        media: query,
        onchange: null,
        addEventListener() {},
        removeEventListener() {},
        addListener() {},
        removeListener() {},
        dispatchEvent: () => false,
    });
    Element.prototype.scrollIntoView ??= () => {};
}
