using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class EquipmentController
    {
        [RequestMapping]
        public object DoGetEquipmentSlots(
            IdSession session, ReqGetEquipmentSlots request, long playerId) =>
            EquipmentModule.Instance.HandlerGet(session, request, playerId);

        [RequestMapping]
        public object DoUpgradeEquipment(
            IdSession session, ReqUpgradeEquipment request, long playerId) =>
            EquipmentModule.Instance.HandlerUpgrade(session, request, playerId);

        [RequestMapping]
        public object DoSetEquipment(
            IdSession session, ReqSetEquipment request, long playerId) =>
            EquipmentModule.Instance.HandlerSet(session, request, playerId);

        [RequestMapping]
        public object DoDecomposeEquipment(
            IdSession session, ReqDecomposeEquipment request, long playerId) =>
            EquipmentModule.Instance.HandlerDecompose(session, request, playerId);
    }
}
