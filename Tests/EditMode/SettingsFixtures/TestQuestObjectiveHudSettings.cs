using UnityEngine;

namespace GameCore.Tests
{
    // Unity can only save a ScriptableObject asset when its class lives in a file of the same name.
    [GameCoreSettings("Game/Quest", Order = 20, Title = "Objective HUD", Description = "Labels of the objective panel.")]
    public sealed class TestQuestObjectiveHudSettings : ScriptableObject
    {
        public string PhaseLabelKey = "Quest/quest_phase_title";
    }
}
