using global::Core.Services;
using Managers.Interface;
using Managers.Server.Saving;
using Players.Services;
using StellarWorks.Assets;
using StellarWorks.Core;
using StellarWorks.Game.Assets;
using StellarWorks.Gameplay;
using UI.Loading;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using GameMode = Managers.Interface.MainGameSceneLoadData.GameMode;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeLoadingScreen : IDisposable
    {
        private const string GameScene = "MainGame";
        private const double FadeSeconds = .35;
        private const double WallpaperIntervalSeconds = 5;
        private const double WallpaperFadeSeconds = .5;
        private const int WallpaperByteLimit = 8 * 1024 * 1024;
        private static readonly AssetReference DefaultWallpaper = new("stellarworks", "wallpapers/stellar-drive-rings.png");

        private readonly GameBootstrap _game;
        private readonly Framework _framework;
        private readonly System.Random _random = new();
        private Queue<AssetReference> _wallpapers = new();
        private AssetReference? _currentWallpaper;
        private LoadingScreenView? _view;
        private SceneRequest? _request;
        private int? _worldScene;
        private int? _readyFrame;
        private double _startedAt;
        private double? _fadeOutAt;
        private double _nextWallpaperAt;
        private double? _wallpaperFadeAt;
        private bool _joining;
        private bool _dispatching;
        private bool _presentationFailed;

        internal NativeLoadingScreen(GameBootstrap game, Framework framework) => (_game, _framework) = (game, framework);

        internal static void Describe(PatchPlan plan)
        {
            var owner = typeof(NativeLoadingScreen);
            plan.Add(PatchTargets.Method(typeof(SceneManager), nameof(SceneManager.LoadScene), typeof(void),
                typeof(string), typeof(LoadSceneMode)), owner, prefix: nameof(BeforeLoadScene));
            plan.Add(PatchTargets.Method(typeof(ServerStateLoader), "LoadWorldFromSavedGame", typeof(void), typeof(string)),
                owner, finalizer: nameof(AfterLoadSave));
        }

        private static bool BeforeLoadScene(string __0, LoadSceneMode __1) =>
            __0 != GameScene || __1 != LoadSceneMode.Single || GameBootstrap.Current?.LoadingScreen?.QueueScene() != true;

        private static void AfterLoadSave(Exception? __exception)
        {
            if (__exception != null)
            {
                GameBootstrap.Current?.LoadingScreen?.Cancel();
            }
        }

        private bool QueueScene()
        {
            if (_dispatching || _presentationFailed || _game.WorldFailurePending)
            {
                return false;
            }
            if (_request != null)
            {
                return true;
            }

            var scene = SceneManager.GetActiveScene();
            var mode = MainGameSceneLoadData.Mode;
            if (scene.buildIndex != 0 || mode == GameMode.Undefined)
            {
                return false;
            }

            var request = new SceneRequest(scene.handle, mode, MainGameSceneLoadData.SaveFileFullName, MainGameSceneLoadData.SteamJoinId);
            if (!Show(request.Mode, request.SavePath, opacity: 0))
            {
                return false;
            }

            _request = request;
            return true;
        }

        internal void SceneLoaded(int buildIndex, string sceneName)
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.buildIndex != buildIndex || scene.name != sceneName)
            {
                return;
            }

            if (sceneName != GameScene)
            {
                if (_worldScene.HasValue || (_request is { } request && request.Origin != scene.handle))
                {
                    Cancel();
                }
                return;
            }
            if (_presentationFailed || _game.WorldFailurePending || _worldScene == scene.handle)
            {
                return;
            }

            var mode = MainGameSceneLoadData.Mode;
            if (_view == null || _worldScene.HasValue)
            {
                if (mode == GameMode.Undefined || !Show(mode, MainGameSceneLoadData.SaveFileFullName, opacity: 1))
                {
                    return;
                }
            }

            _worldScene = scene.handle;
            _request = null;
            if (_view is { HasModWallpaper: false } view)
            {
                try
                {
                    var stock = Object.FindFirstObjectByType<LoadingScreenDisabler>();
                    var background = stock != null && stock.gameObject.scene.handle == scene.handle
                        ? stock.GetComponentsInChildren<Graphic>().FirstOrDefault(graphic =>
                            graphic.transform.parent == stock.transform && graphic is Image or RawImage)
                        : null;
                    if (background != null)
                    {
                        view.UseNativeBackground(background);
                    }
                }
                catch (Exception error)
                {
                    DisablePresentation(error);
                }
            }
        }

        private bool Show(GameMode mode, string? savePath, float opacity)
        {
            try
            {
                Cancel();
                _joining = mode is GameMode.JoinGameSteam or GameMode.JoinGameIp;
                var worldName = _joining || string.IsNullOrWhiteSpace(savePath)
                    ? null
                    : Path.GetFileName(Path.GetDirectoryName(savePath));
                var wallpapers = _framework.LoadingWallpapers.Distinct().ToArray();
                for (var index = wallpapers.Length - 1; index > 0; index--)
                {
                    var other = _random.Next(index + 1);
                    (wallpapers[index], wallpapers[other]) = (wallpapers[other], wallpapers[index]);
                }
                _wallpapers = new Queue<AssetReference>(wallpapers);
                var wallpaper = ChooseWallpaper();
                if (wallpaper == null)
                {
                    _wallpapers.Enqueue(DefaultWallpaper);
                    wallpaper = ChooseWallpaper();
                }
                _view = new LoadingScreenView(wallpaper, worldName, LoadStatus(), opacity);
                _startedAt = Time.realtimeSinceStartupAsDouble;
                _nextWallpaperAt = _startedAt + WallpaperIntervalSeconds;
                return true;
            }
            catch (Exception error)
            {
                DisablePresentation(error);
                return false;
            }
        }

        private Texture2D? ChooseWallpaper()
        {
            while (_wallpapers.TryDequeue(out var asset))
            {
                Texture2D wallpaper;
                try
                {
                    wallpaper = UnityModels.ReadTexture(_framework.Paths.Read(asset, WallpaperByteLimit), asset.ToString(), linear: false);
                }
                catch (Exception error)
                {
                    _framework.Log($"Skipping loading wallpaper '{asset}': {error.GetBaseException().Message}");
                    continue;
                }

                if (_currentWallpaper != null)
                {
                    _wallpapers.Enqueue(_currentWallpaper);
                }
                _currentWallpaper = asset;
                return wallpaper;
            }

            return null;
        }

        internal void Update()
        {
            if (_view == null)
            {
                return;
            }

            try
            {
                Advance(_view);
            }
            catch (Exception error)
            {
                var request = _request;
                DisablePresentation(error);
                if (request is { DispatchedFrame: null } && request.Origin == SceneManager.GetActiveScene().handle)
                {
                    Dispatch(request, Time.frameCount);
                }
            }
        }

        private void Advance(LoadingScreenView view)
        {
            var scene = SceneManager.GetActiveScene();
            var frame = Time.frameCount;
            if (_request is { } request)
            {
                // The native single-scene load activates on the next frame.
                if (request.Origin != scene.handle || (request.DispatchedFrame is int sent && frame > sent + 1))
                {
                    Cancel();
                    return;
                }
            }
            else if (_worldScene != scene.handle)
            {
                Cancel();
                return;
            }

            var now = Time.realtimeSinceStartupAsDouble;
            var elapsed = Math.Max(0, now - _startedAt);
            var opacity = _worldScene.HasValue ? 1f : Mathf.Clamp01((float)(elapsed / FadeSeconds));
            if (_readyFrame == null && _worldScene.HasValue && _game.World is { View.State: WorldState.Loaded } &&
                ServiceLocator.GetService<PlayersClientTracker>()?.LocalPlayer != null)
            {
                _readyFrame = frame;
            }

            if (_readyFrame is int ready && frame > ready)
            {
                _fadeOutAt ??= now;
                opacity = 1f - Mathf.Clamp01((float)((now - _fadeOutAt.Value) / FadeSeconds));
                if (opacity <= 0)
                {
                    Cancel();
                    return;
                }
            }

            var complete = _readyFrame.HasValue;
            var estimate = (float)(.9 * (1 - Math.Exp(-elapsed / 3)));
            AdvanceWallpaper(view, now);
            view.Render(opacity, complete ? 1f : estimate, complete ? "Loading complete" : LoadStatus());

            if (_request is { DispatchedFrame: null } waiting && opacity >= 1)
            {
                waiting.OpaqueFrame ??= frame;
                if (frame > waiting.OpaqueFrame.Value)
                {
                    Dispatch(waiting, frame);
                }
            }
        }

        private void AdvanceWallpaper(LoadingScreenView view, double now)
        {
            if (_wallpaperFadeAt is double started)
            {
                var blend = Mathf.Clamp01((float)((now - started) / WallpaperFadeSeconds));
                view.SetWallpaperBlend(blend);
                if (blend >= 1)
                {
                    _wallpaperFadeAt = null;
                    _nextWallpaperAt = now + WallpaperIntervalSeconds - WallpaperFadeSeconds;
                }
                return;
            }

            if (!_readyFrame.HasValue && _wallpapers.Count > 0 && now >= _nextWallpaperAt &&
                ChooseWallpaper() is { } wallpaper)
            {
                view.BeginWallpaperFade(wallpaper);
                _wallpaperFadeAt = Time.realtimeSinceStartupAsDouble;
            }
        }

        private string LoadStatus()
        {
            if (_game.World is { View.State: WorldState.Loaded })
            {
                return "Entering world";
            }
            if (_joining)
            {
                return _game.World == null ? "Connecting to host" : "Loading world";
            }
            return "Loading save";
        }

        private void Dispatch(SceneRequest request, int frame)
        {
            request.DispatchedFrame = frame;
            _dispatching = true;
            try
            {
                MainGameSceneLoadData.Mode = request.Mode;
                MainGameSceneLoadData.SaveFileFullName = request.SavePath;
                MainGameSceneLoadData.SteamJoinId = request.SteamJoinId;
                SceneManager.LoadScene(GameScene, LoadSceneMode.Single);
            }
            catch (Exception error)
            {
                Cancel();
                _game.FailWorld($"Could not load the game scene: {error}");
            }
            finally
            {
                _dispatching = false;
            }
        }

        internal void Cancel()
        {
            var view = _view;
            _view = null;
            _request = null;
            _worldScene = null;
            _readyFrame = null;
            _fadeOutAt = null;
            _wallpapers.Clear();
            _currentWallpaper = null;
            _wallpaperFadeAt = null;
            try
            {
                view?.Dispose();
            }
            catch (Exception error)
            {
                _framework.Log($"Could not release the loading screen: {error}");
            }
        }

        private void DisablePresentation(Exception error)
        {
            _presentationFailed = true;
            Cancel();
            _framework.Log($"Custom loading screen is unavailable: {error}");
        }

        public void Dispose() => Cancel();

        private sealed record SceneRequest(int Origin, GameMode Mode, string? SavePath, ulong SteamJoinId)
        {
            internal int? OpaqueFrame { get; set; }
            internal int? DispatchedFrame { get; set; }
        }
    }
}
