using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家技能等级
    ///</summary>
    public partial class Player_skill
    {
           public Player_skill(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:SkillUpgrade.SkillID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int skill_id {get;set;}

           /// <summary>
           /// Desc:当前技能等级
           /// Default:1
           /// Nullable:False
           /// </summary>           
           public ushort level {get;set;}

           /// <summary>
           /// Desc:并发控制版本号
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public uint version {get;set;}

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
