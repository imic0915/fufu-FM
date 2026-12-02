(function () {
    "use strict";

    let ytPlayer = null;
    let isPlayerReady = false;
    let activeVideoId = "";
    let requestedVideoId = "";
    let isSwitchingVideo = false;
    let wantPlaying = false;
    let sdkLoadFailedReason = "";
    let timePollHandle = null;
    let pendingReadyWaiters = [];

    function postToHost(payload) {
        if (window.chrome && window.chrome.webview) {
            window.chrome.webview.postMessage(payload);
        }
    }

    function emitEvent(eventName, payload) {
        postToHost({
            type: "event",
            eventName: eventName,
            payload: payload || {}
        });
    }

    function respond(id, ok, data, error) {
        postToHost({
            type: "response",
            id: id,
            ok: ok,
            data: data || null,
            error: error || null
        });
    }

    function enforceIframeReferrerPolicy() {
        const container = document.getElementById("yt-player");
        const iframe = container && container.tagName === "IFRAME"
            ? container
            : document.querySelector("iframe");

        if (iframe) {
            iframe.setAttribute("referrerpolicy", "strict-origin-when-cross-origin");
            iframe.setAttribute("allow", "autoplay; encrypted-media; picture-in-picture");
            return true;
        }

        return false;
    }

    function ensurePlayerReady() {
        if (isPlayerReady && ytPlayer) {
            return Promise.resolve(ytPlayer);
        }

        if (sdkLoadFailedReason) {
            return Promise.reject(new Error(sdkLoadFailedReason));
        }

        return new Promise((resolve, reject) => {
            const waiter = {
                resolve: (player) => {
                    clearTimeout(waiter.timer);
                    resolve(player);
                },
                reject: (err) => {
                    clearTimeout(waiter.timer);
                    reject(err);
                },
                timer: null
            };

            waiter.timer = setTimeout(() => {
                const idx = pendingReadyWaiters.indexOf(waiter);
                if (idx >= 0) {
                    pendingReadyWaiters.splice(idx, 1);
                }
                reject(new Error("YouTube IFrame Player 初始化超时，请检查网络连接 (youtube.com)。"));
            }, 15000);

            pendingReadyWaiters.push(waiter);
        });
    }

    function mapStateName(stateCode) {
        if (typeof window.YT === "undefined" || !window.YT.PlayerState) {
            return "unknown";
        }

        switch (stateCode) {
            case window.YT.PlayerState.PLAYING: return "playing";
            case window.YT.PlayerState.PAUSED: return "paused";
            case window.YT.PlayerState.ENDED: return "ended";
            case window.YT.PlayerState.BUFFERING: return "buffering";
            case window.YT.PlayerState.CUED: return "cued";
            default: return "unstarted";
        }
    }

    function getLoadedVideoId() {
        if (!ytPlayer || !ytPlayer.getVideoData) {
            return "";
        }
        try {
            const data = ytPlayer.getVideoData();
            return data && data.video_id ? String(data.video_id) : "";
        } catch (_) {
            return "";
        }
    }

    function emitStateSnapshot(stateName) {
        if (!ytPlayer) {
            return;
        }

        const loadedId = getLoadedVideoId();
        if (requestedVideoId && loadedId && loadedId !== requestedVideoId) {
            return;
        }

        if (loadedId && loadedId === requestedVideoId) {
            activeVideoId = loadedId;
            if (stateName === "playing") {
                isSwitchingVideo = false;
            }
        }

        let pos = 0;
        let dur = 0;
        if (!isSwitchingVideo) {
            try {
                pos = Number(ytPlayer.getCurrentTime() || 0);
                dur = Number(ytPlayer.getDuration() || 0);
            } catch (_) {
                // Ignore transient getters before playback buffer populates
            }
        }

        emitEvent("player.stateChanged", {
            state: stateName,
            videoId: activeVideoId || requestedVideoId,
            positionSeconds: isFinite(pos) ? pos : 0,
            durationSeconds: isFinite(dur) ? dur : 0
        });
    }

    function startPolling() {
        if (timePollHandle !== null) {
            return;
        }

        timePollHandle = setInterval(() => {
            if (!ytPlayer || !isPlayerReady || isSwitchingVideo) {
                return;
            }

            const loadedId = getLoadedVideoId();
            if (requestedVideoId && loadedId && loadedId !== requestedVideoId) {
                return;
            }

            try {
                const pos = Number(ytPlayer.getCurrentTime() || 0);
                const dur = Number(ytPlayer.getDuration() || 0);
                emitEvent("player.timeUpdated", {
                    videoId: activeVideoId || requestedVideoId,
                    positionSeconds: isFinite(pos) ? pos : 0,
                    durationSeconds: isFinite(dur) ? dur : 0
                });
            } catch (_) {
                // Ignore transient errors
            }
        }, 250);
    }

    function stopPolling() {
        if (timePollHandle !== null) {
            clearInterval(timePollHandle);
            timePollHandle = null;
        }
    }

    function translateYouTubeError(code) {
        switch (Number(code)) {
            case 2: return "无效的 YouTube 视频 ID 或请求参数 (Error 2)。";
            case 5: return "HTML5 播放器内核加载视频流失败 (Error 5)。";
            case 100: return "未找到该曲目，或原视频已被删除/设为私享 (Error 100)。";
            case 101:
            case 150:
                return "该曲目版权方禁止在第三方嵌入式播放器中直接播放 (Error " + code + ")，可换试其他版本或官方纯音频源。";
            case 153:
                return "YouTube 播放器配置或 Referer 验证异常 (Error 153)。";
            default:
                return "YouTube 播放器返回错误代码 " + code + "。";
        }
    }

    function handleSdkScriptFailure() {
        sdkLoadFailedReason = "无法加载 https://www.youtube.com/iframe_api，请检查网络连接或代理环境。";
        const waiters = pendingReadyWaiters.splice(0, pendingReadyWaiters.length);
        waiters.forEach(w => w.reject(new Error(sdkLoadFailedReason)));
        emitEvent("bridge.sdkLoadFailed", { message: sdkLoadFailedReason });
    }

    window.__onYouTubeSdkScriptError = handleSdkScriptFailure;

    window.onYouTubeIframeAPIReady = function () {
        const container = document.getElementById("yt-player");
        let observer = null;
        if (!enforceIframeReferrerPolicy() && container && typeof MutationObserver !== "undefined") {
            observer = new MutationObserver(() => {
                if (enforceIframeReferrerPolicy() && observer) {
                    observer.disconnect();
                    observer = null;
                }
            });
            observer.observe(container.parentNode || document.body, { childList: true, subtree: true });
        }

        ytPlayer = new window.YT.Player("yt-player", {
            height: "200",
            width: "200",
            host: "https://www.youtube.com",
            playerVars: {
                autoplay: 1,
                controls: 0,
                disablekb: 1,
                fs: 0,
                playsinline: 1,
                rel: 0,
                enablejsapi: 1,
                origin: window.location.origin
            },
            events: {
                onReady: function () {
                    if (enforceIframeReferrerPolicy() && observer) {
                        observer.disconnect();
                        observer = null;
                    }
                    sdkLoadFailedReason = "";
                    isPlayerReady = true;
                    const waiters = pendingReadyWaiters.splice(0, pendingReadyWaiters.length);
                    waiters.forEach(w => w.resolve(ytPlayer));
                    emitEvent("bridge.sdkReady", { origin: window.location.origin });
                },
                onStateChange: function (evt) {
                    const stateName = mapStateName(evt.data);
                    const loadedId = getLoadedVideoId();
                    if (requestedVideoId && loadedId && loadedId !== requestedVideoId) {
                        return;
                    }

                    if (stateName === "cued" && wantPlaying && (activeVideoId || requestedVideoId) && ytPlayer) {
                        try { ytPlayer.playVideo(); } catch (_) { }
                    }
                    if (stateName === "playing") {
                        isSwitchingVideo = false;
                        startPolling();
                    } else if (stateName === "paused" || stateName === "ended") {
                        if (stateName === "ended") {
                            wantPlaying = false;
                        }
                        stopPolling();
                    }

                    emitStateSnapshot(stateName);
                    if (stateName === "ended") {
                        emitEvent("player.ended", { videoId: activeVideoId || requestedVideoId });
                    }
                },
                onError: function (evt) {
                    stopPolling();
                    isSwitchingVideo = false;
                    wantPlaying = false;
                    const loadedId = getLoadedVideoId();
                    if (requestedVideoId && loadedId && loadedId !== requestedVideoId) {
                        return;
                    }
                    emitEvent("player.error", {
                        videoId: activeVideoId || requestedVideoId,
                        code: String(evt.data),
                        message: translateYouTubeError(evt.data)
                    });
                }
            }
        });
    };

    async function dispatchCommand(action, payload) {
        switch (action) {
            case "youtube.playVideo": {
                const videoId = payload && payload.videoId ? String(payload.videoId) : "";
                if (!videoId) {
                    throw new Error("缺少 videoId 参数。");
                }
                const startSeconds = payload && typeof payload.startSeconds === "number" ? payload.startSeconds : 0;
                stopPolling();
                requestedVideoId = videoId;
                activeVideoId = videoId;
                isSwitchingVideo = true;
                wantPlaying = true;

                const player = await ensurePlayerReady();
                if (typeof payload.volume === "number") {
                    player.setVolume(Math.max(0, Math.min(100, Math.round(payload.volume * 100))));
                }
                if (payload && payload.isMuted) {
                    player.mute();
                } else {
                    player.unMute();
                }

                player.loadVideoById({ videoId: videoId, startSeconds: startSeconds });
                return { playing: true, videoId: videoId };
            }

            case "youtube.play": {
                const player = await ensurePlayerReady();
                isSwitchingVideo = false;
                wantPlaying = true;
                player.playVideo();
                return { playing: true };
            }

            case "youtube.pause": {
                wantPlaying = false;
                if (ytPlayer && isPlayerReady) {
                    ytPlayer.pauseVideo();
                }
                stopPolling();
                return { paused: true };
            }

            case "youtube.stop": {
                wantPlaying = false;
                stopPolling();
                requestedVideoId = "";
                activeVideoId = "";
                isSwitchingVideo = false;
                if (ytPlayer && isPlayerReady) {
                    ytPlayer.stopVideo();
                }
                return { stopped: true };
            }

            case "youtube.seekTo": {
                const seconds = payload && typeof payload.seconds === "number" ? Math.max(0, payload.seconds) : 0;
                const player = await ensurePlayerReady();
                player.seekTo(seconds, true);
                return { positionSeconds: seconds };
            }

            case "youtube.setVolume": {
                if (ytPlayer && isPlayerReady) {
                    const vol = payload && typeof payload.volume === "number"
                        ? Math.max(0, Math.min(100, Math.round(payload.volume * 100)))
                        : 75;
                    ytPlayer.setVolume(vol);
                    if (payload && payload.isMuted) {
                        ytPlayer.mute();
                    } else {
                        ytPlayer.unMute();
                    }
                }
                return { ok: true };
            }

            default:
                throw new Error("未知的 YouTube 桥接指令：" + action);
        }
    }

    if (window.chrome && window.chrome.webview) {
        window.chrome.webview.addEventListener("message", async (event) => {
            const msg = event.data;
            if (!msg || msg.type !== "command" || !msg.id) {
                return;
            }

            try {
                const result = await dispatchCommand(msg.action, msg.payload || {});
                respond(msg.id, true, result, null);
            } catch (err) {
                respond(msg.id, false, null, {
                    code: err && err.code ? String(err.code) : "BRIDGE_ERROR",
                    message: err && err.message ? err.message : String(err)
                });
            }
        });
    }

    (function loadYouTubeSdkScript() {
        const script = document.createElement("script");
        script.src = "https://www.youtube.com/iframe_api";
        script.async = true;
        script.referrerPolicy = "strict-origin-when-cross-origin";
        script.onerror = handleSdkScriptFailure;
        (document.head || document.body || document.documentElement).appendChild(script);
    })();
})();
