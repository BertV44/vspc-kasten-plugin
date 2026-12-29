export {};

// What jsdom lacks and the UI kit uses. Plain tests run in node, where there is no window.
if (typeof window !== 'undefined') {
    await import('@testing-library/jest-dom/vitest');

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
