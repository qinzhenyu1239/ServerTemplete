using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家编队槽位
    ///</summary>
    public partial class Player_formation_slot
    {
           public Player_formation_slot(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:玩法模块ID：0、1、2
           /// Default:
           /// Nullable:False
           /// </summary>           
           public byte module_id {get;set;}

           /// <summary>
           /// Desc:编队ID：0-4
           /// Default:
           /// Nullable:False
           /// </summary>           
           public byte formation_id {get;set;}

           /// <summary>
           /// Desc:零基槽位序号
           /// Default:
           /// Nullable:False
           /// </summary>           
           public byte slot_index {get;set;}

           /// <summary>
           /// Desc:Character配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int character_id {get;set;}

    }
}
