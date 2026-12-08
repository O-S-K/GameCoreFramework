using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public struct SurvivorSceneSetup
    {
        public Transform Player;
        public Camera TopDownCamera;
        public SurvivorEnemyVisual EnemyPrefab;
        public SurvivorBulletVisual BulletPrefab;
        public SurvivorBulletVisual EnemyOrbPrefab;
        public SurvivorSawbladeVisual SawbladePrefab;
        public SurvivorTransientVfxVisual LightningBeamPrefab;
        public SurvivorBulletVisual FireballPrefab;
        public SurvivorBossTelegraphVisual BossTelegraphPrefab;
        public SurvivorXpGemVisual GemPrefab;
        public SurvivorPickupVisual PickupPrefab;
        public GameObject HitBurstVfxPrefab;
    }
}
