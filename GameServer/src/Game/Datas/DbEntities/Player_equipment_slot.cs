using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家六类装备槽及槽位等级
    ///</summary>
    public partial class Player_equipment_slot
    {
           public Player_equipment_slot(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:装备槽类型：1~6，对应Item表装备类型
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short slot_type {get;set;}

           /// <summary>
           /// Desc:槽位等级：1~100
           /// Default:1
           /// Nullable:False
           /// </summary>           
           public short slot_level {get;set;}

           /// <summary>
           /// Desc:当前穿戴的Item配置表ID，NULL表示未穿戴
           /// Default:
           /// Nullable:True
           /// </summary>           
           public int? equipped_item_id {get;set;}

           /// <summary>
           /// Desc:
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

           /// <summary>
           /// Desc:
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
