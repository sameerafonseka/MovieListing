const observers = new Map();

export function observe(id, element, dotNetRef) {
    disconnect(id);
    if (!element) {
        return;
    }

    const observer = new IntersectionObserver(entries => {
        if (entries.some(entry => entry.isIntersecting)) {
            dotNetRef.invokeMethodAsync("OnInfiniteScrollTriggered").catch(() => {});
        }
    }, {
        root: null,
        rootMargin: "700px 0px",
        threshold: 0
    });

    observer.observe(element);
    observers.set(id, observer);
}

export function disconnect(id) {
    const observer = observers.get(id);
    if (observer) {
        observer.disconnect();
        observers.delete(id);
    }
}
