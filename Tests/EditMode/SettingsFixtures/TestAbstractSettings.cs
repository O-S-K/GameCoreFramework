using UnityEngine;

namespace GameCore.Tests
{
    // Unity can only save a ScriptableObject asset when its class lives in a file of the same name.
    [GameCoreSettings("Game/Broken")]
    public abstract class TestAbstractSettings : ScriptableObject { }
}
