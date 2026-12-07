using global::Core.Services;
using MelonLoader.Utils;
using Players.Services;
using Saving.Interface.Model;
using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Core;
using StellarWorks.Game.Internal;
using StellarWorks.Game.Internal.UI;
using StellarWorks.Gameplay;
using StellarWorks.Networking;
using StellarWorks.Persistence;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace StellarWorks.Game
{
    internal sealed partial class GameBootstrap : IDisposable
    {
        private readonly Framework _framework;
        private readonly Action<string> _log;
        private NativeKeyboard? _keyboard;
        private string? _failure;
        private bool _ending;

        internal static GameBootstrap? Current { get; private set; }

        internal GameBootstrap(Action<string> log)
        {
            _log = log;
            var assetRoot = Path.Combine(MelonEnvironment.ModsDirectory, "StellarWorks");
            var dataDirectory = Path.Combine(Application.persistentDataPath, "StellarWorks");
            var database = Path.Combine(dataDirectory, "global.db");
            _framework = new Framework(assetRoot, database, log, () => RuntimeBundle.PrepareSqlite(dataDirectory));
            Current = this;
            InstallIntegrations();
            if (_framework.Modules.Active("parts"))
            {
                StellarWorksApi.Install(_framework);
            }
        }

        internal NativePartFactory Factory { get; private set; } = null!;
        internal NativeContent Definitions => Factory.Content;
        internal NativeOptions? Options { get; private set; }
        internal NativeCraftingBench? Crafting { get; private set; }
        internal NativeLoadingScreen? LoadingScreen { get; private set; }
        internal NativeConsole? Console { get; private set; }
        internal NativeConsoleCommands? ConsoleCommands { get; private set; }
        internal ContentPatches? Content { get; private set; }
        internal NetworkBridge? Network { get; private set; }
        internal NativeWorld? World { get; private set; }
        internal bool NetworkInterestAvailable => _framework.Modules.Active("native-network-interest");
        internal string? LastWorldError { get; private set; }
        internal bool Ready => _framework.Modules.Active("native-ready");
        internal bool WorldFailurePending => _failure != null;

        private static bool GuardMainGame() => Current?.CanStartWorld() ?? true;

        private static void MainGameStartFailed(Exception? __exception)
        {
            if (__exception != null)
            {
                Current?.LoadingScreen?.Cancel();
            }
        }

        internal bool CanStartWorld()
        {
            if (Ready)
            {
                return true;
            }

            FailWorld(WorldUnavailableMessage());
            return false;
        }

        private string WorldUnavailableMessage()
        {
            var dependency = _framework.Modules.Result("native-ready").MissingDependency;
            return $"StellarWorks cannot safely start the world. Required integration '{dependency}' is unavailable. See the compatibility report.";
        }

        internal void Preload()
        {
            try
            {
                if (Ready)
                {
                    Factory.Preload();
                }
                else
                {
                    _framework.Freeze();
                }
            }
            catch (Exception error)
            {
                Report($"StellarWorks content could not be frozen: {error}");
            }

            if (_framework.Frozen)
            {
                Report($"StellarWorks protocol {RegistryTransfer.Protocol}.");
            }
        }

        internal void LoadWorld(ISavedGameFile save, bool template)
        {
            _framework.CheckThread();
            if (!Ready)
            {
                throw new InvalidOperationException(WorldUnavailableMessage());
            }
            if (World != null)
            {
                EndWorld();
            }

            LastWorldError = null;
            var opened = template ? SaveCoordinator.NewWorld() : OpenFile(save);
            Factory.BindParts(opened.Snapshot.Mappings, fromServer: false);
            World = new NativeWorld(_framework.OpenWorld(opened, authority: true), Factory, _framework.Components, _framework.Gameplay);
            Content!.Refresh();
            Network!.Bind(World);
            Report($"World {opened.Id:N} has {Factory.Settings.Count} registered StellarWorks parts.");
        }

        private OpenedWorld OpenFile(ISavedGameFile save)
        {
            var path = save?.SaveFileInfo ?? throw new InvalidDataException("The native world has no save file.");
            Factory.Preload();
            return SaveCoordinator.Load(path.DirectoryName!, File.ReadAllText(path.FullName), Report,
                _framework.Parts.Definitions.ContainsKey);
        }

        internal void AcceptRemote(Guid worldId, string? digest, RegistryMappings mappings)
        {
            _framework.CheckThread();
            if (!Ready)
            {
                throw new InvalidDataException(WorldUnavailableMessage());
            }

            Factory.LoadAssets();
            if (Factory.ManifestDigest != digest)
            {
                throw new InvalidDataException("StellarWorks registrations, component options or assets differ from the server.");
            }
            if (World is { } current)
            {
                if (current.Id != worldId || !Definitions.Mappings.Rows.SequenceEqual(mappings.Rows))
                {
                    throw new InvalidDataException("The server's StellarWorks world or content registry changed.");
                }
                return;
            }

            var opened = new OpenedWorld(worldId, WorldSnapshot.Empty());
            Factory.BindParts(mappings.Rows, fromServer: true);
            World = new NativeWorld(_framework.OpenWorld(opened, authority: false), Factory, _framework.Components, _framework.Gameplay);
            Content!.Refresh();
            Network!.Bind(World);
            LastWorldError = null;
            Report($"Accepted StellarWorks world {worldId:N} and its typed native content mappings.");
        }

        internal void Update()
        {
            if (_failure != null)
            {
                LoadingScreen?.Cancel();
                LastWorldError = _failure;
                _failure = null;
                var network = NetworkBridge.FindNetwork();
                try
                {
                    if (network != null && network.IsClientStarted)
                    {
                        network.ClientManager.StopConnection();
                    }
                    if (network != null && network.IsServerStarted)
                    {
                        network.ServerManager.StopConnection(true);
                    }
                }
                finally
                {
                    EndWorld();
                    if (SceneManager.GetActiveScene().buildIndex != 0)
                    {
                        SceneManager.LoadScene(0);
                    }
                    Cursor.lockState = CursorLockMode.None;
                    Cursor.visible = true;
                }
                return;
            }

            try
            {
                if (Ready)
                {
                    if (World is { Authority: false, View.State: WorldState.Opening } remote &&
                        ServiceLocator.GetService<PlayersClientTracker>()?.LocalPlayer != null)
                    {
                        remote.FinishRemoteLoad();
                    }

                    World?.FlushLifecycle();
                    World?.Resources.Flush();
                    Network?.Update();
                }
            }
            catch (Exception error)
            {
                FailWorld($"StellarWorks world stopped after an integration error: {error}");
            }

            if (!WorldFailurePending)
            {
                LoadingScreen?.Update();
            }
            Options?.Update();
            Crafting?.Update();
            _keyboard?.Update(Options?.IsOpen == true, Options?.CapturingBinding == true);
        }

        internal void EndWorld()
        {
            if (_ending)
            {
                return;
            }

            _ending = true;
            try
            {
                _framework.BeginWorldUnload();
                JigsawPlacementPatches.EndWorld();
                var nativeWorld = World;
                World = null;
                if (nativeWorld != null)
                {
                    EndLocalInterfaceSession();
                    Cleanup("native world", nativeWorld.Dispose);
                }
                if (Content != null)
                {
                    Cleanup("content providers", Content.Clear);
                }
                if (Factory != null)
                {
                    Cleanup("native models", Factory.Clear);
                }
                if (Network != null)
                {
                    Cleanup("network state", Network.Reset);
                }
            }
            finally
            {
                try
                {
                    _framework.EndWorld();
                }
                finally
                {
                    _ending = false;
                }
            }
        }

        private void Cleanup(string resource, Action release)
        {
            try
            {
                release();
            }
            catch (Exception error)
            {
                Report($"Could not release {resource} during world teardown: {error}");
            }
        }

        internal void EndLocalInterfaceSession()
        {
            LoadingScreen?.Cancel();
            ConsoleCommands?.ResetWorld();
            if (Crafting != null)
            {
                Cleanup("crafting bench", Crafting.Close);
            }
            if (Console != null)
            {
                Cleanup("command console", Console.EndSession);
            }
            if (Options != null)
            {
                Cleanup("native Options", Options.EndSession);
            }
            if (_keyboard != null)
            {
                Cleanup("mod shortcut input", _keyboard.EndSession);
            }
        }

        internal void FailLoad(SessionRole role, string reason)
        {
            if (_failure != null)
            {
                return;
            }

            _framework.Gameplay.LoadFailed.Publish(new WorldLoadFailedEvent(_framework.World?.View, role, reason));
            FailWorld(reason);
        }

        internal void FailWorld(string error)
        {
            if (_failure != null)
            {
                return;
            }

            Report(error);
            _failure = error;
        }

        internal void Report(string message) => _log(message);

        internal void RefreshPresentation() => Factory?.RefreshPresentation();

        public void Dispose()
        {
            EndWorld();
            if (Current == this)
            {
                Current = null;
            }

            StellarWorksApi.Uninstall();
            _framework.Dispose();
        }
    }
}
