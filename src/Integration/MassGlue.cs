using ClimbTogether.Game.Economy;
using ClimbTogether.Game.Entities;

namespace ClimbTogether.Integration
{
    public sealed class MassGlueModule : CtModule
    {
        public override string Name => "MassGlue";
        public override int Order => 111;
        public override void Init() => MassSpeed.Apply = MassControl.ApplyFrameMultiplier;
    }
}
