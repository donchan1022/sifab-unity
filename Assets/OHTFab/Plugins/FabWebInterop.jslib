mergeInto(LibraryManager.library, {
    FabWebEmitState: function (json) {
        if (typeof window.fabUnityState === 'function') window.fabUnityState(UTF8ToString(json));
    }
});
