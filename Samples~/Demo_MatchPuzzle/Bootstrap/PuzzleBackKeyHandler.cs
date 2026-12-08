using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// Unscaled tickable that routes Escape / Back button presses into IUIService.GoBackAsync (IBackHandler).
    /// </summary>
    internal sealed class PuzzleBackKeyHandler : IUnscaledTickable
    {
        private readonly IUIService _ui;
        private readonly PuzzleSessionState _state;

        public PuzzleBackKeyHandler(IUIService ui, PuzzleSessionState state)
        {
            _ui = ui;
            _state = state;
        }

        public void UnscaledTick(float unscaledDeltaTime)
        {
            if (!Input.GetKeyDown(KeyCode.Escape)) return;

            if (_state.HammerModeActive.Value)
            {
                _state.HammerModeActive.Value = false;
                _state.StatusMessage.Value = "Hammer targeting cancelled.";
                return;
            }

            HandleEscapeAsync().Forget();
        }

        private async UniTaskVoid HandleEscapeAsync()
        {
            bool handled = await _ui.GoBackAsync();
            if (!handled && !_ui.IsOpen<PuzzleSettingsPopupView>())
                _ui.Open<PuzzleSettingsPopupView>();
        }
    }
}
