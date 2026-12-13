using UnityEngine;

namespace GameCore.Tests
{
    // Unity can only save a ScriptableObject asset when its class lives in a file of the same name.
    [GameCoreSettings("Quest", Order = 30)]
    public sealed class TestQuestObjectiveConfig : ScriptableObject
    {
        public int MinQuestReward = 3;
    }
}
