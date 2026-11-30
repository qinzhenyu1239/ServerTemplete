using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家签到及里程碑奖励记录
    ///</summary>
    public partial class Player_sign_in_record
    {
           public Player_sign_in_record(){


           }
           /// <summary>
           /// Desc:签到或里程碑记录ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long id {get;set;}

           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:1实际签到，2里程碑奖励记录
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short record_type {get;set;}

           /// <summary>
           /// Desc:实际签到对应日期，里程碑记录为空
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? sign_date {get;set;}

           /// <summary>
           /// Desc:签到月份YYYYMM，仅实际签到记录使用
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string month_key {get;set;}

           /// <summary>
           /// Desc:是否补签，仅实际签到记录使用
           /// Default:true
           /// Nullable:False
           /// </summary>           
           public bool is_makeup {get;set;}

           /// <summary>
           /// Desc:是否计入永久累计签到，仅实际签到记录使用
           /// Default:true
           /// Nullable:False
           /// </summary>           
           public bool counts_toward_lifetime {get;set;}

           /// <summary>
           /// Desc:本次月度签到奖励是否领取，仅实际签到记录使用
           /// Default:true
           /// Nullable:False
           /// </summary>           
           public bool monthly_reward_claimed {get;set;}

           /// <summary>
           /// Desc:里程碑周期：1周，2月，3永久累计
           /// Default:
           /// Nullable:True
           /// </summary>           
           public short period_type {get;set;}

           /// <summary>
           /// Desc:周如2026W48，月如202611，永久累计固定为LIFETIME
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string period_key {get;set;}

           /// <summary>
           /// Desc:里程碑奖励配置ID
           /// Default:
           /// Nullable:True
           /// </summary>           
           public int? milestone_id {get;set;}

           /// <summary>
           /// Desc:解锁该里程碑所需签到次数
           /// Default:
           /// Nullable:True
           /// </summary>           
           public uint required_sign_count {get;set;}

           /// <summary>
           /// Desc:里程碑领取状态：0待领取，1已领取
           /// Default:
           /// Nullable:True
           /// </summary>           
           public short claim_status {get;set;}

           /// <summary>
           /// Desc:里程碑解锁时的奖励快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string reward_snapshot_json {get;set;}

           /// <summary>
           /// Desc:记录创建时间（UTC）
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:里程碑奖励领取时间（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? claimed_at {get;set;}

    }
}
