using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///装备槽升级扣费记录
    ///</summary>
    public partial class Player_equipment_upgrade_record
    {
           public Player_equipment_upgrade_record(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>
           public long player_id {get;set;}

           /// <summary>
           /// Desc:装备槽类型：1~6
           /// Default:
           /// Nullable:False
           /// </summary>
           public short slot_type {get;set;}

           /// <summary>
           /// Desc:升级前等级
           /// Default:
           /// Nullable:False
           /// </summary>
           public short previous_level {get;set;}

           /// <summary>
           /// Desc:升级后等级
           /// Default:
           /// Nullable:False
           /// </summary>
           public short target_level {get;set;}

           /// <summary>
           /// Desc:升级实际扣费及各道具变动前后余额
           /// Default:
           /// Nullable:False
           /// </summary>
           public string item_changes_json {get;set;}

           /// <summary>
           /// Desc:升级时间（UTC）
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>
           public DateTime created_at {get;set;}

    }
}
