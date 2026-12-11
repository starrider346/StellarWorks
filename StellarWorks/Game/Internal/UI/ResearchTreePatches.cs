using System.Reflection;
using System.Runtime.CompilerServices;
using Core.Values;
using MelonLoader;
using Players.LocalClient.Controls;
using Research.Interface.Services;
using Research.Interface.Values;
using StellarWorks.API;
using TMPro;
using UI.Research;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class ResearchTreeSession
    {
        internal ResearchCamera? Camera;
        internal ContentId? Selected;
        internal System.Numerics.Vector2? SelectedPosition;
    }

    internal static class ResearchTreePatches
    {
        private static readonly ConditionalWeakTable<ResearchCanvas, Attachment> Attachments = new();
        private static readonly ConditionalWeakTable<NativeWorld, ResearchTreeSession> Sessions = new();
        private static FieldInfo _info = null!, _selected = null!, _wrapper = null!, _content = null!, _title = null!, _purchase = null!;
        private static MethodInfo _refresh = null!, _visibility = null!;
        private static object _hidden = null!, _questionMark = null!, _shown = null!;

        internal static void Describe(PatchPlan plan)
        {
            var canvas = typeof(ResearchCanvas);
            var details = typeof(ResearchInfo);
            _info = PatchTargets.Field(canvas, "info", details);
            _selected = PatchTargets.Field(canvas, "_selectedResearch", typeof(ResearchSettings));
            PatchTargets.Field(canvas, "menuObject", typeof(GameObject));
            PatchTargets.Field(canvas, "colorPalette", typeof(GameColorPalette));
            _wrapper = PatchTargets.Field(details, "wrapper", typeof(GameObject));
            _content = PatchTargets.Field(details, "contentTransform", typeof(Transform));
            _title = PatchTargets.Field(details, "techName", typeof(TMP_Text));
            _purchase = PatchTargets.Field(details, "researchButton", typeof(Button));

            var buttonType = canvas.GetNestedType("ButtonType", BindingFlags.NonPublic) ??
                throw new MissingMemberException(canvas.FullName, "ButtonType");
            _hidden = Enum.Parse(buttonType, "Hidden");
            _questionMark = Enum.Parse(buttonType, "QuestionMark");
            _shown = Enum.Parse(buttonType, "Shown");
            _visibility = PatchTargets.Method(canvas, "GetButtonSownType", buttonType, typeof(ResearchSettings));
            var generate = PatchTargets.Method(canvas, "GenerateButtons", typeof(void));
            PatchTargets.UniqueCall(PatchTargets.OriginalCode(generate), _visibility);
            _refresh = PatchTargets.Method(canvas, "RefreshButtons", typeof(void));
            plan.Add(_refresh, typeof(ResearchTreePatches), prefix: nameof(Refreshing));
            plan.Add(PatchTargets.Method(canvas, "Start", typeof(void)), typeof(ResearchTreePatches), postfix: nameof(Started));
            plan.Add(PatchTargets.Method(typeof(PlayerLeavableObjectControl), nameof(PlayerLeavableObjectControl.OnLeave),
                typeof(void), typeof(InputAction.CallbackContext)), typeof(ResearchTreePatches), prefix: nameof(LeavingInteraction));
            plan.Add(PatchTargets.Method(typeof(PlayerChatControl), nameof(PlayerChatControl.StartChat),
                typeof(void), typeof(InputAction.CallbackContext)), typeof(ResearchTreePatches), prefix: nameof(StartingChat));
        }

        private static bool LeavingInteraction(InputAction.CallbackContext __0)
        {
            if (!__0.started || __0.control?.device is not Keyboard)
            {
                return true;
            }
            var focus = EventSystem.current?.currentSelectedGameObject;
            if (focus == null || focus.GetComponent<TMP_InputField>() == null)
            {
                return true;
            }
            var view = focus.GetComponentInParent<ResearchTreeView>();
            return view == null || !view.isActiveAndEnabled;
        }

        private static bool StartingChat(InputAction.CallbackContext __0)
        {
            if (!__0.performed || __0.control is not KeyControl { keyCode: Key.Enter or Key.NumpadEnter })
            {
                return true;
            }

            var focus = EventSystem.current?.currentSelectedGameObject;
            var view = focus != null && focus.activeInHierarchy
                ? focus.GetComponentInParent<ResearchTreeView>()
                : UnityEngine.Object.FindAnyObjectByType<ResearchTreeView>();
            return view == null || !view.isActiveAndEnabled;
        }

        private static bool Refreshing(ResearchCanvas __instance, GameObject ___menuObject, ResearchInfo ___info,
            GameColorPalette ___colorPalette, IResearchProvider ____researchProvider, ref List<ResearchSelectButton> ____buttons)
        {
            var game = GameBootstrap.Current;
            if (game?.World is not { } world || ____researchProvider == null)
            {
                return true;
            }
            var attachment = Attachments.GetValue(__instance, _ => new Attachment(___menuObject, ___info));
            if (attachment.Failed)
            {
                return true;
            }
            try
            {
                if (attachment.View == null)
                {
                    var root = OptionsLayout.Rect("StellarWorks Research", __instance.transform, active: false);
                    attachment.Root = root.gameObject;
                    var view = root.gameObject.AddComponent<ResearchTreeView>();
                    attachment.View = view;
                    var style = new ResearchTreeStyle((TMP_Text)_title.GetValue(___info)!, ___colorPalette,
                        ___menuObject, (Button)_purchase.GetValue(___info)!);
                    view.Initialize(__instance, game.Definitions, ____researchProvider, ___info, style,
                        Sessions.GetValue(world, _ => new ResearchTreeSession()));
                    view.Refresh();

                    ____buttons = new List<ResearchSelectButton>();
                    _info.SetValue(__instance, view.NativeInfo);
                    ___menuObject.SetActive(false);
                    ___info.gameObject.SetActive(false);
                    root.gameObject.SetActive(true);
                }
                else
                {
                    attachment.View.Refresh();
                }
                return false;
            }
            catch (Exception error)
            {
                Restore(__instance, attachment, error);
                return true;
            }
        }

        private static void Started(ResearchCanvas __instance)
        {
            if (!Attachments.TryGetValue(__instance, out var attachment) || attachment.View == null)
            {
                return;
            }
            try
            {
                attachment.View.Open();
            }
            catch (Exception error)
            {
                FallBack(__instance, error);
            }
        }

        internal static ResearchInspectorControls InspectorControls(ResearchInfo info) => new(
            (GameObject)_wrapper.GetValue(info)!, (RectTransform)_content.GetValue(info)!,
            (TMP_Text)_title.GetValue(info)!, (Button)_purchase.GetValue(info)!);

        internal static ResearchNodeState? Reveal(ResearchCanvas canvas, ResearchSettings settings, IResearchProvider provider)
        {
            if (settings.hideFromTechTree || !settings.availableInDemo)
            {
                return null;
            }
            var result = _visibility.Invoke(canvas, new object[] { settings });
            if (Equals(result, _hidden) || Equals(result, _questionMark))
            {
                return ResearchNodeState.Unknown;
            }
            if (!Equals(result, _shown))
            {
                throw new InvalidDataException("The native research reveal rule returned an unknown state.");
            }
            if (provider.IsResearched(settings.id))
            {
                return ResearchNodeState.Researched;
            }
            return provider.HasResearchPrerequisite(settings.id) ? ResearchNodeState.Available : ResearchNodeState.Locked;
        }

        internal static bool DetailsShown(ResearchInfo info, ResearchSettings settings)
        {
            var view = info.GetComponentInParent<ResearchTreeView>(true);
            if (view == null)
            {
                return false;
            }
            try
            {
                view.ShowDetails(settings);
            }
            catch (Exception error)
            {
                FallBack(view.Canvas, error);
            }
            return true;
        }

        internal static void FallBack(ResearchCanvas canvas, Exception error)
        {
            if (!Attachments.TryGetValue(canvas, out var attachment) || attachment.Failed)
            {
                return;
            }
            Restore(canvas, attachment, error);
            _refresh.Invoke(canvas, null);
            canvas.SelectResearch((ResearchSettings)_selected.GetValue(canvas)!);
        }

        private static void Restore(ResearchCanvas canvas, Attachment attachment, Exception error)
        {
            attachment.Failed = true;
            attachment.View = null;
            _info.SetValue(canvas, attachment.Info);
            OptionsLayout.Destroy(attachment.Root);
            attachment.Menu.SetActive(attachment.MenuActive);
            attachment.Info.gameObject.SetActive(attachment.InfoActive);
            MelonLogger.Warning($"Could not display the StellarWorks research tree. {error}");
        }

        private sealed class Attachment
        {
            internal Attachment(GameObject menu, ResearchInfo info)
            {
                Menu = menu;
                Info = info;
                MenuActive = menu.activeSelf;
                InfoActive = info.gameObject.activeSelf;
            }

            internal GameObject Menu { get; }
            internal ResearchInfo Info { get; }
            internal bool MenuActive { get; }
            internal bool InfoActive { get; }
            internal GameObject? Root;
            internal ResearchTreeView? View;
            internal bool Failed;
        }
    }
}
