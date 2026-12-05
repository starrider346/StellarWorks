using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using HarmonyLib;
using Managers.Server.Saving;
using Newtonsoft.Json;
using Saving.Interface.Model;
using Saving.Serialization.V15;
using Saving.Services;
using Saving.Services.IO;
using Saving.Services.Model;
using StellarWorks.Gameplay;
using StellarWorks.Persistence;

namespace StellarWorks.Game.Internal
{
    internal static class SavePatches
    {
        [ThreadStatic] private static int _templates;
        [ThreadStatic] private static SaveAttempt? _attempt;
        [ThreadStatic] private static NativeSave? _writing;
        private static readonly ConstructorInfo ReplaceWriter = typeof(StreamWriter).GetConstructor(new[]
            { typeof(string), typeof(bool), typeof(Encoding) })!;

        internal static void DescribeWorld(PatchPlan plan)
        {
            var owner = typeof(SavePatches);
            plan.Add(PatchTargets.Method(typeof(ServerStateLoader), "LoadWorldFromStreamingAssetSave", typeof(void), typeof(string)),
                owner, prefix: nameof(StartTemplate), finalizer: nameof(EndTemplate));
            plan.Add(PatchTargets.Method(typeof(ServerStateLoader), "LoadWorldFromFileEntry", typeof(void), typeof(ISavedGameFile)),
                owner, prefix: nameof(Load), postfix: nameof(WorldLoaded), finalizer: nameof(WorldLoadFailed));
        }

        internal static void Describe(PatchPlan plan)
        {
            var owner = typeof(SavePatches);
            var writer = PatchTargets.Method(typeof(SaveFileWriter), "WriteGameFile", typeof(GameFileInfo),
                typeof(SerializableGameWorld), typeof(string), typeof(string));
            VerifyWriter(PatchTargets.OriginalCode(writer));
            plan.Add(PatchTargets.Method(typeof(GameSaver), "SaveGame", typeof(void), typeof(SaveGameParams)),
                owner, prefix: nameof(CanRequestSave));
            plan.Add(PatchTargets.Method(typeof(GameSaver), "SaveGame", typeof(void), typeof(string)),
                owner, prefix: nameof(BeforeNativeSnapshot), finalizer: nameof(AfterNativeSave));
            plan.Add(writer, owner, prefix: nameof(BeginSave), transpiler: nameof(PrepareGeneration),
                postfix: nameof(SaveFinished), finalizer: nameof(EndWrite));
        }

        private static void StartTemplate() => _templates++;
        private static void EndTemplate() => _templates--;
        private static void Load(ISavedGameFile __0) => GameBootstrap.Current?.LoadWorld(__0, _templates != 0);
        private static void WorldLoaded(bool __runOriginal)
        {
            if (GameBootstrap.Current is not { } game)
            {
                return;
            }
            if (!__runOriginal || game.World == null)
            {
                game.FailLoad(SessionRole.Authority, "The native world loader exited before reconstructing the StellarWorks session.");
                return;
            }
            game.World.VerifyRestored();
        }

        private static void WorldLoadFailed(Exception? __exception)
        {
            if (__exception != null)
            {
                GameBootstrap.Current?.FailLoad(SessionRole.Authority, $"World load stopped: {__exception}");
            }
        }

        private static bool CanRequestSave()
        {
            if (GameBootstrap.Current is not { } game)
            {
                return true;
            }
            if (!game.WorldFailurePending && game.World is { View.CanMutate: true, Flushing: false } && _attempt == null && _writing == null)
            {
                return true;
            }
            game.Report("Native save request rejected while StellarWorks is busy or has no loaded authority.");
            return false;
        }

        private static bool BeforeNativeSnapshot(string __0, out SaveAttempt? __state)
        {
            __state = null;
            if (GameBootstrap.Current is not { } game)
            {
                return true;
            }
            if (!CanRequestSave())
            {
                return false;
            }
            var world = game.World!;
            _attempt = __state = new SaveAttempt(Name(__0), world);
            world.View.Saving = true;
            world.FlushLifecycle();
            world.Gameplay.BeforeSave.Publish(new WorldSavingEvent(world.View, __state.Name));
            __state.CanWrite = true;
            return true;
        }

        private static void AfterNativeSave(SaveAttempt? __state, Exception? __exception)
        {
            if (__state == null)
            {
                return;
            }
            try
            {
                ReportAttempt(__state, __exception);
            }
            finally
            {
                __state.World.View.Saving = false;
                _attempt = null;
            }
        }

        private static void BeginSave(string __1, out NativeSave? __state)
        {
            __state = null;
            if (GameBootstrap.Current is not { } game)
            {
                return;
            }
            if (game.World is not { Authority: true } world)
            {
                throw new InvalidOperationException("The native writer requires an authoritative StellarWorks world.");
            }
            if (_writing != null || _attempt is { CanWrite: false })
            {
                throw new InvalidOperationException("A StellarWorks write is already in progress.");
            }
            var direct = _attempt == null;
            if (direct && !CanRequestSave())
            {
                throw new InvalidOperationException("The native writer cannot start while StellarWorks is busy.");
            }
            var attempt = _attempt ?? new SaveAttempt(Name(__1), world);
            attempt.CanWrite = false;
            world.View.Saving = true;
            _writing = __state = new NativeSave(__1, attempt, direct);
        }

        private static MethodInfo NativeSerializer() => PatchTargets.Method(typeof(JsonConvert), nameof(JsonConvert.SerializeObject),
            typeof(string), typeof(object), typeof(Formatting), typeof(JsonSerializerSettings));

        private static IEnumerable<CodeInstruction> PrepareGeneration(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            code[VerifyWriter(code)].operand = AccessTools.DeclaredMethod(typeof(SavePatches), nameof(SerializeWorld));
            var create = code[PatchTargets.UniqueCall(code, AccessTools.Method(typeof(File), nameof(File.CreateText)))];
            create.operand = AccessTools.DeclaredMethod(typeof(SavePatches), nameof(CreateNativeSave));
            var replace = code.Single(instruction => instruction.opcode == OpCodes.Newobj && Equals(instruction.operand, ReplaceWriter));
            replace.opcode = OpCodes.Call;
            replace.operand = AccessTools.DeclaredMethod(typeof(SavePatches), nameof(ReplaceNativeSave));
            var close = code[PatchTargets.UniqueCall(code, AccessTools.Method(typeof(TextWriter), nameof(TextWriter.Close)))];
            close.opcode = OpCodes.Call;
            close.operand = AccessTools.DeclaredMethod(typeof(SavePatches), nameof(CloseNativeSave));
            return code;
        }

        private static int VerifyWriter(IReadOnlyList<CodeInstruction> code)
        {
            var serialize = PatchTargets.UniqueCall(code, NativeSerializer());
            var create = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(File), nameof(File.CreateText),
                typeof(StreamWriter), typeof(string)));
            var write = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(TextWriter), nameof(TextWriter.Write),
                typeof(void), typeof(string)));
            var close = PatchTargets.UniqueCall(code, PatchTargets.Method(typeof(TextWriter), nameof(TextWriter.Close), typeof(void)));
            var replace = code.Select((instruction, index) => (instruction, index)).Single(item =>
                item.instruction.opcode == OpCodes.Newobj && Equals(item.instruction.operand, ReplaceWriter)).index;
            if (!(serialize < replace && replace < create && create < write && write < close))
            {
                throw new InvalidOperationException("The native writer must serialize before creating or replacing its destination.");
            }
            return serialize;
        }

        private static string SerializeWorld(object world, Formatting format, JsonSerializerSettings settings)
        {
            var json = JsonConvert.SerializeObject(world, format, settings);
            if (_writing is not { } write)
            {
                return json;
            }
            var authority = write.Attempt.World;
            var snapshot = authority.Capture((SerializableGameWorld)world);
            write.Prepared = SaveCoordinator.Prepare(write.Directory, json, authority.Id, snapshot);
            return write.Prepared.Json;
        }

        private static StreamWriter CreateNativeSave(string path) => ReplaceNativeSave(path, false, new UTF8Encoding(false));

        private static StreamWriter ReplaceNativeSave(string path, bool append, Encoding encoding)
        {
            if (_writing is not { Prepared: not null } save)
            {
                return new StreamWriter(path, append, encoding);
            }
            if (append)
            {
                throw new InvalidOperationException("StellarWorks requires the native writer to replace the complete save.");
            }
            save.File = new AtomicSaveFile(path, encoding);
            return save.File.Writer;
        }

        private static void CloseNativeSave(TextWriter writer)
        {
            if (_writing?.File is { } file && ReferenceEquals(file.Writer, writer))
            {
                file.Publish();
            }
            else
            {
                writer.Close();
            }
        }

        private static void SaveFinished(GameFileInfo? __result, NativeSave? __state)
        {
            if (__state?.Prepared is not { } save || __result?.SaveFileInfo == null)
            {
                return;
            }
            var game = GameBootstrap.Current!;
            SaveCoordinator.Complete(save, __result.SaveFileInfo.FullName, game.Report);
            __state.Attempt.Generation = Guid.ParseExact(save.Generation, "N");
            game.Report($"Committed StellarWorks save generation {save.Generation}.");
        }

        private static void EndWrite(NativeSave? __state, Exception? __exception)
        {
            if (__state == null || !ReferenceEquals(_writing, __state))
            {
                return;
            }
            try
            {
                try
                {
                    __state.File?.Dispose();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    GameBootstrap.Current?.Report($"Could not remove the temporary native save: {error.Message}");
                }
                finally
                {
                    __state.Prepared?.Dispose();
                }
                if (__state.Direct)
                {
                    ReportAttempt(__state.Attempt, __exception);
                }
            }
            finally
            {
                _writing = null;
                if (__state.Direct)
                {
                    __state.Attempt.World.View.Saving = false;
                }
            }
        }

        private static void ReportAttempt(SaveAttempt attempt, Exception? failure)
        {
            if (attempt.Reported)
            {
                return;
            }
            attempt.Reported = true;
            var world = attempt.World;
            if (attempt.Generation is { } generation)
            {
                world.Gameplay.Saved.Publish(new WorldSavedEvent(world.View, attempt.Name, generation));
                return;
            }
            var reason = failure?.Message ?? "The native writer did not complete a paired StellarWorks generation.";
            GameBootstrap.Current?.Report($"Save '{attempt.Name}' stopped: {failure?.ToString() ?? reason}");
            world.Gameplay.SaveFailed.Publish(new WorldSaveFailedEvent(world.View, attempt.Name, reason));
        }

        private static string Name(string directory) => Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        private sealed record SaveAttempt(string Name, NativeWorld World)
        {
            internal bool CanWrite { get; set; }
            internal Guid? Generation { get; set; }
            internal bool Reported { get; set; }
        }

        private sealed record NativeSave(string Directory, SaveAttempt Attempt, bool Direct)
        {
            internal PreparedSave? Prepared { get; set; }
            internal AtomicSaveFile? File { get; set; }
        }
    }
}
