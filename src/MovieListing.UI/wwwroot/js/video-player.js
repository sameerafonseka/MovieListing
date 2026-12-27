const players = new Map();

export function attach(id, element, dotNetRef) {
    detach(id);
    if (!element) {
        return;
    }

    const notify = (method, ...args) => {
        try {
            dotNetRef.invokeMethodAsync(method, ...args).catch(() => {});
        } catch {
        }
    };

    const entry = {
        element,
        handlers: {
            loading: () => notify("OnLoading"),
            ready: () => notify("OnReady"),
            error: () => {
                let code = 0;
                try {
                    code = element.error ? element.error.code : 0;
                } catch {
                }
                notify("OnError", code);
            }
        }
    };

    element.addEventListener("loadstart", entry.handlers.loading);
    element.addEventListener("loadedmetadata", entry.handlers.ready);
    element.addEventListener("canplay", entry.handlers.ready);
    element.addEventListener("error", entry.handlers.error);
    players.set(id, entry);

    if (element.error) {
        entry.handlers.error();
    } else if (element.readyState >= 1) {
        entry.handlers.ready();
    }

    // Browsers may only allow this when it follows the click closely; if blocked, the native controls remain.
    try {
        const attempt = element.play();
        if (attempt && typeof attempt.catch === "function") {
            attempt.catch(() => {});
        }
    } catch {
    }
}

export function detach(id) {
    const entry = players.get(id);
    if (!entry) {
        return;
    }

    players.delete(id);
    const element = entry.element;
    try {
        element.removeEventListener("loadstart", entry.handlers.loading);
        element.removeEventListener("loadedmetadata", entry.handlers.ready);
        element.removeEventListener("canplay", entry.handlers.ready);
        element.removeEventListener("error", entry.handlers.error);
        element.pause();
        element.removeAttribute("src");
        element.load();
    } catch {
    }
}
