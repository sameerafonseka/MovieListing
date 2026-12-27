const entries = new Map();
let apiPromise = null;

function loadApi() {
    if (window.YT && typeof window.YT.Player === "function") {
        return Promise.resolve();
    }

    if (!apiPromise) {
        apiPromise = new Promise((resolve, reject) => {
            const timeout = setTimeout(() => reject(new Error("YouTube player API did not load.")), 10000);
            const previous = window.onYouTubeIframeAPIReady;
            window.onYouTubeIframeAPIReady = () => {
                clearTimeout(timeout);
                if (typeof previous === "function") {
                    previous();
                }
                resolve();
            };

            const script = document.createElement("script");
            script.src = "https://www.youtube.com/iframe_api";
            script.async = true;
            script.onerror = () => {
                clearTimeout(timeout);
                reject(new Error("YouTube player API failed to load."));
            };
            document.head.appendChild(script);
        });
    }

    return apiPromise;
}

export async function create(id, container, videoKey, dotNetRef) {
    destroy(id);
    await loadApi();

    return new Promise((resolve, reject) => {
        const entry = {
            container,
            player: null,
            timer: null,
            dotNetRef,
            settled: false
        };
        entries.set(id, entry);

        const host = document.createElement("div");
        host.className = "trailer-player__frame";
        container.replaceChildren(host);

        const playerVars = {
            controls: 0,
            rel: 0,
            modestbranding: 1,
            iv_load_policy: 3,
            playsinline: 1,
            disablekb: 1,
            fs: 0,
            autoplay: 0,
            enablejsapi: 1
        };
        if (window.location.origin && window.location.origin !== "null") {
            playerVars.origin = window.location.origin;
        }

        const player = new YT.Player(host, {
            videoId: videoKey,
            width: "100%",
            height: "100%",
            playerVars,
            events: {
                onReady: event => {
                    const target = event.target;
                    const duration = target.getDuration() || 0;
                    dotNetRef.invokeMethodAsync("OnPlayerReady", duration).catch(() => {});
                    startUpdates(id, target, dotNetRef);
                    try {
                        target.playVideo();
                    } catch {
                    }
                    if (!entry.settled) {
                        entry.settled = true;
                        resolve();
                    }
                },
                onStateChange: event => {
                    const target = event.target;
                    if (event.data === YT.PlayerState.ENDED) {
                        // Loop back to the paused poster state so YouTube's end-screen suggestions never stay visible.
                        try {
                            target.seekTo(0, true);
                            target.pauseVideo();
                        } catch {
                        }
                        dotNetRef.invokeMethodAsync("OnTimeUpdate", 0, target.getDuration() || 0).catch(() => {});
                    }
                    dotNetRef.invokeMethodAsync("OnPlayerStateChanged", event.data).catch(() => {});
                },
                onError: event => {
                    dotNetRef.invokeMethodAsync("OnPlayerError", event.data).catch(() => {});
                    if (!entry.settled) {
                        entry.settled = true;
                        reject(new Error("YouTube player error " + event.data));
                    }
                }
            }
        });
        entry.player = player;
    });
}

function startUpdates(id, player, dotNetRef) {
    const entry = entries.get(id);
    if (!entry) {
        return;
    }

    if (entry.timer) {
        clearInterval(entry.timer);
    }

    entry.timer = setInterval(() => {
        try {
            const state = player.getPlayerState();
            if (state === 1 || state === 3) {
                dotNetRef
                    .invokeMethodAsync("OnTimeUpdate", player.getCurrentTime() || 0, player.getDuration() || 0)
                    .catch(() => {});
            }
        } catch {
        }
    }, 250);
}

export function togglePlay(id) {
    const entry = entries.get(id);
    if (!entry || !entry.player) {
        return;
    }

    if (entry.player.getPlayerState() === 1) {
        entry.player.pauseVideo();
    } else {
        entry.player.playVideo();
    }
}

export function seekTo(id, seconds) {
    const entry = entries.get(id);
    if (!entry || !entry.player) {
        return;
    }

    try {
        entry.player.seekTo(Number(seconds) || 0, true);
    } catch {
    }
}

export function toggleMute(id) {
    const entry = entries.get(id);
    if (!entry || !entry.player) {
        return false;
    }

    try {
        if (entry.player.isMuted()) {
            entry.player.unMute();
        } else {
            entry.player.mute();
        }
        return entry.player.isMuted();
    } catch {
        return false;
    }
}

export function toggleFullscreen(element) {
    if (!element) {
        return;
    }

    if (document.fullscreenElement) {
        document.exitFullscreen().catch(() => {});
    } else if (element.requestFullscreen) {
        element.requestFullscreen().catch(() => {});
    }
}

export function destroy(id) {
    const entry = entries.get(id);
    if (!entry) {
        return;
    }

    entries.delete(id);
    if (entry.timer) {
        clearInterval(entry.timer);
    }

    try {
        if (entry.player && typeof entry.player.destroy === "function") {
            entry.player.destroy();
        }
    } catch {
    }

    try {
        entry.container.replaceChildren();
    } catch {
    }
}
