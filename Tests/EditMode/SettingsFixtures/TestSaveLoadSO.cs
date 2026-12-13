using UnityEngine;

namespace GameCore.Tests
{
    // Unity can only save a ScriptableObject asset when its class lives in a file of the same name.
    [GameCoreSettings("Package/SaveLoad")]
    public sealed class TestSaveLoadSO : ScriptableObject
    {
        public bool Encrypt;
    }
}
