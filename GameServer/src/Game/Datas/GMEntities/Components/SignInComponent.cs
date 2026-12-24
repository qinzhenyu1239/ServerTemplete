using Game.Core.GM_SignIn;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using System.Collections.Generic;

public struct SignInComponent
{
    public bool isLoaded;
    public bool pendingLevelUnlock;
    public List<Player_sign_in_record> records;
    public Dictionary<int, Player_sign_in_milestone_claim> milestoneClaims;

    public static void Init(GM_PlayerEntity entity) => Reset(entity);
    public static void Reset(GM_PlayerEntity entity)
    {
        entity.uSignIn.pendingLevelUnlock = false;
        Invalidate(entity);
    }

    public static void Invalidate(GM_PlayerEntity entity)
    {
        entity.uSignIn.isLoaded = false;
        entity.uSignIn.records = new List<Player_sign_in_record>();
        entity.uSignIn.milestoneClaims = new Dictionary<int, Player_sign_in_milestone_claim>();
    }

    public static void EnsureLoaded(GM_PlayerEntity entity)
    {
        if (!entity.uSignIn.isLoaded) GM_SignInMgr.Instance.ReloadSignInComponent(entity);
    }
}
