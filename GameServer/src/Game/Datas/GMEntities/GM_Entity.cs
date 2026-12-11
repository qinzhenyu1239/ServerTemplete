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

        public CharacterComponent uCharacter;

        public GachaComponent uGacha;

        public ChapterComponent uChapter;
        public TowerComponent uTower;
        public SkillUpgradeComponent uSkillUpgrade;
        internal Game.Core.GM_MonsterAtlas.MonsterAtlasEntry[] uMonsterAtlas;

        public FormationComponent uFormation;
        public EquipmentComponent uEquipment;
        public GemComponent uGem;
        public RedDotComponent uRedDot;
        public MailComponent uMail;
        public ShopComponent uShop;
        public SignInComponent uSignIn;
        internal TaskComponent uTask;
        internal (int ActivityId, long Cycle, int OpenDay)[] TaskRedDotPeriods;

    }

    // public class GM_NPCEntity : BaseEntity {}
    // public class GM_MonestEntity : BaseEntity {}

}
