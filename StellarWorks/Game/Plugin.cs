using System.Runtime.CompilerServices;
using MelonLoader;
using StellarWorks.Game;
using StellarWorks.Game.Internal;
using UnityEngine;
using UnityEngine.SceneManagement;

[assembly: MelonInfo(typeof(Plugin), "StellarWorks", "1.2.0", "StriderDev")]
[assembly: MelonGame("CuriousOwlGames", "StellarDrive")]
[assembly: MelonPriority(-1000)]
[assembly: MelonOptionalDependencies("Microsoft.Data.Sqlite", "SharpGLTF.Core", "SQLitePCLRaw.batteries_v2", "SQLitePCLRaw.core")]

namespace StellarWorks.Game
{
    public sealed class Plugin : MelonMod
    {
        private GameBootstrap? _game;
        private string? _dismissedError;

        public override void OnInitializeMelon()
        {
            RuntimeBundle.InstallResolver();
            StartGameIntegration();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void StartGameIntegration() => _game = new GameBootstrap(message => LoggerInstance.Msg(message));
        public override void OnLateInitializeMelon() => _game?.Preload();

        public override void OnUpdate()
        {
            if (GameBootstrap.Current != null)
            {
                _game?.Update();
            }
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName) =>
            _game?.LoadingScreen?.SceneLoaded(buildIndex, sceneName);

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            if (buildIndex == 0 && SceneManager.GetActiveScene().buildIndex == 0)
            {
                _game?.EndWorld();
            }
            else if (sceneName == "MainGame")
            {
                _game?.CanStartWorld();
            }
        }

        public override void OnGUI()
        {
            if (_game?.LastWorldError is not { } error || error == _dismissedError)
            {
                return;
            }
            var width = Mathf.Min(640, Screen.width - 32);
            GUILayout.BeginArea(new Rect((Screen.width - width) * .5f, 40, width, 280), GUI.skin.box);
            GUILayout.Label("StellarWorks stopped loading the world");
            var detail = error.Split('\n')[0];
            GUILayout.Label(detail);
            if (GUILayout.Button("Dismiss"))
            {
                _dismissedError = error;
            }
            GUILayout.EndArea();
        }

        public override void OnDeinitializeMelon()
        {
            try
            {
                _game?.Dispose();
            }
            finally
            {
                RuntimeBundle.RemoveResolver();
            }
        }
    }
}
