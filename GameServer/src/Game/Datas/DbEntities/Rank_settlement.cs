using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///排行榜活动最终结算与奖励发放记录
    ///</summary>
    public partial class Rank_settlement
    {
           public Rank_settlement(){


           }
           /// <summary>
           /// Desc:结算记录ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long id {get;set;}

           /// <summary>
           /// Desc:活动实例ID，对应activity.id
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long activity_id {get;set;}

           /// <summary>
           /// Desc:玩家ID，对应player.id
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:最终名次，从1开始
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int rank_no {get;set;}

           /// <summary>
           /// Desc:结算时最终分数
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long score {get;set;}

           /// <summary>
           /// Desc:排行榜奖励JSON快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string reward_snapshot {get;set;}

           /// <summary>
           /// Desc:0待发放，1发送中，2已发送，3失败
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int reward_status {get;set;}

           /// <summary>
           /// Desc:奖励邮件ID
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long mail_id {get;set;}

           /// <summary>
           /// Desc:结算Unix秒
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long settled_time {get;set;}

           /// <summary>
           /// Desc:奖励发送尝试次数
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int reward_attempts {get;set;}

           /// <summary>
           /// Desc:最近一次奖励发送错误
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string reward_error {get;set;}

    }
}
