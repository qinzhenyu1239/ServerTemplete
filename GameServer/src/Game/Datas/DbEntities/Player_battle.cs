using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家通用战斗记录
    ///</summary>
    public partial class Player_battle
    {
           public Player_battle(){


           }
           /// <summary>
           /// Desc:服务端生成的战斗唯一ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long battle_id {get;set;}

           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:战斗类型：1章节，2爬塔
           /// Default:1
           /// Nullable:False
           /// </summary>           
           public short battle_type {get;set;}

           /// <summary>
           /// Desc:赛季ID；非赛季玩法固定为0
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int season_id {get;set;}

           /// <summary>
           /// Desc:关卡配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int stage_id {get;set;}

           /// <summary>
           /// Desc:0进行中，1已结算，2已过期，3已取消
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public short status {get;set;}

           /// <summary>
           /// Desc:0未结算，1通关，2失败
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public short battle_result {get;set;}

           /// <summary>
           /// Desc:本次战斗到达的最高波次
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ushort highest_wave {get;set;}

           /// <summary>
           /// Desc:体力道具ID
           /// Default:10027
           /// Nullable:False
           /// </summary>           
           public int stamina_item_id {get;set;}

           /// <summary>
           /// Desc:开始战斗时实际扣除的体力快照
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public uint stamina_cost {get;set;}

           /// <summary>
           /// Desc:服务端实际发放的奖励快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string reward_json {get;set;}

           /// <summary>
           /// Desc:开始战斗时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime started_at {get;set;}

           /// <summary>
           /// Desc:结算完成时间
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? settled_at {get;set;}

           /// <summary>
           /// Desc:未结算战斗的过期时间
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime expires_at {get;set;}

           /// <summary>
           /// Desc:主线开战实际体力扣除快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string item_changes_json {get;set;}

    }
}
