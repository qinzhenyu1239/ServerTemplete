using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家道具背包
    ///</summary>
    public partial class Player_item
    {
           public Player_item(){


           }
           /// <summary>
           /// Desc:记录ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public ulong id {get;set;}

           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:Item配置表ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int item_id {get;set;}

           /// <summary>
           /// Desc:宝石词缀配置ID（GemID.ID），非宝石为NULL
           /// Default:
           /// Nullable:True
           /// </summary>           
           public int? affix_id {get;set;}

           /// <summary>
           /// Desc:拥有数量
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong quantity {get;set;}

           /// <summary>
           /// Desc:是否正在使用：0否，1装备穿戴或皮肤启用
           /// Default:true
           /// Nullable:False
           /// </summary>           
           public bool is_on_use {get;set;}

           /// <summary>
           /// Desc:上次每日体力赠送判定日期，仅恢复类物品使用
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? last_daily_grant_date {get;set;}

           /// <summary>
           /// Desc:上次体力恢复结算时间（UTC），仅恢复类物品使用
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? stamina_settled_at {get;set;}

           /// <summary>
           /// Desc:普通物品聚合唯一键
           /// Default:
           /// Nullable:True
           /// </summary>           
           public int? aggregate_item_id {get;set;}

    }
}
