using UnityEngine;

namespace GameCore.Tests
{
    // Unity can only save a ScriptableObject asset when its class lives in a file of the same name.
    [GameCoreSettings("Game/Quest", Order = 10)]
    public sealed class TestQuestCardSettings : ScriptableObject
    {
        public string ClaimLabelKey = "Quest/quest_claim_btn";
        public float RingSeconds = 1.8f;
    }
}
