using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家编队版本
    ///</summary>
    public partial class Player_formation
    {
           public Player_formation(){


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
           public short module_id {get;set;}

           /// <summary>
           /// Desc:编队ID：0-4
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short formation_id {get;set;}

           /// <summary>
           /// Desc:乐观锁版本
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong version {get;set;}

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
