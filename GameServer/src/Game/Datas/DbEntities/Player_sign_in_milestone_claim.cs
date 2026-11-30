using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家永久累计签到里程碑奖励领取状态
    ///</summary>
    public partial class Player_sign_in_milestone_claim
    {
           public Player_sign_in_milestone_claim(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:永久累计签到奖励配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int milestone_id {get;set;}

           /// <summary>
           /// Desc:解锁所需永久累计签到天数
           /// Default:
           /// Nullable:False
           /// </summary>           
           public uint milestone_days {get;set;}

           /// <summary>
           /// Desc:领取状态：0待领取，1已领取
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public short claim_status {get;set;}

           /// <summary>
           /// Desc:解锁时的奖励快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string reward_snapshot_json {get;set;}

           /// <summary>
           /// Desc:达到累计签到条件的时间（UTC）
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime unlocked_at {get;set;}

           /// <summary>
           /// Desc:奖励领取时间（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? claimed_at {get;set;}

    }
}
