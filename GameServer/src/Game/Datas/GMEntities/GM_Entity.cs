namespace Game.Datas.GMEntities {

    public class BaseEntity
    {
        public RGameComponent uRoomGame;

        public TransformComponent uTransform;

        public WGameComponent uWorldGame;

        public StatusComponent uStatus;

        public NavComponent uNav;

        public AStarComponent uAStarNav;

        public PropsComponent uProps;

        public SkillAndBuffComponent uSkillAndBuff;

        public AOIComponent uAoi;

        public RVOComponent uRvo;
    }

    public class GM_PlayerEntity : BaseEntity {

        public PlayerComponent uPlayer;

        public BackpackComponent uBackpack;

        public ItemComponent uItem;

        // Last published views survive item/gem cache invalidation, but never outlive the player.
        internal Game.Core.GM_Item.ItemInventoryResult InventoryBaseline;
        internal Game.Core.GM_Gem.GemStateResult GemBaseline;

        public CharacterComponent uCharacter;

        public GachaComponent uGacha;

        public ChapterComponent uChapter;
        public AFKComponent uAFK;
        public TowerComponent uTower;
        public SkillUpgradeComponent uSkillUpgrade;
        internal System.Collections.Generic.Dictionary<int, int> uTrapLevels;
        internal Game.Core.GM_MonsterAtlas.MonsterAtlasEntry[] uMonsterAtlas;
        internal int[] uElementalReactionIds;

        public FormationComponent uFormation;
        public EquipmentComponent uEquipment;
        public GemComponent uGem;
        public MailComponent uMail;
        public ShopComponent uShop;
        public SignInComponent uSignIn;
        internal TaskComponent uTask;
        internal OnlineTimeComponent uOnlineTime;
        internal Game.Core.GM_Trap.TrapLayoutState uTrapLayout;

    }

    // public class GM_NPCEntity : BaseEntity {}
    // public class GM_MonestEntity : BaseEntity {}

}
