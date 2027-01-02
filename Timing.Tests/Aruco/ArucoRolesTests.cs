using System.Collections.Generic;
using Timing.Aruco;
using Xunit;

namespace Timing.Tests.Aruco
{
    public class ArucoRolesTests
    {
        private static ArucoTimingSettings Instance(TimingSystemRole role, string ids)
        {
            return new ArucoTimingSettings { Role = role, MarkerIds = ids };
        }

        [Fact]
        public void Reference_IsThePrimaryWhereverItIsListed()
        {
            var split = Instance(TimingSystemRole.Split, "1");
            var primary = Instance(TimingSystemRole.Primary, "0");

            var instances = new[] { split, primary };

            Assert.Same(primary, ArucoRoles.Primary(instances));
            Assert.Same(primary, ArucoRoles.Reference(instances));
        }

        [Fact]
        public void Reference_IsTheFirstSplitWithoutAPrimary()
        {
            var first = Instance(TimingSystemRole.Split, "1");
            var second = Instance(TimingSystemRole.Split, "2");

            var instances = new[] { null, first, second };

            Assert.Null(ArucoRoles.Primary(instances));
            Assert.Same(first, ArucoRoles.Reference(instances));
        }

        [Fact]
        public void Reference_IsNullWithoutInstances()
        {
            Assert.Null(ArucoRoles.Reference(new ArucoTimingSettings[0]));
            Assert.Null(ArucoRoles.Reference(new ArucoTimingSettings[] { null }));
        }

        [Fact]
        public void KeepSinglePrimary_DemotesEveryLaterPrimary()
        {
            var first = Instance(TimingSystemRole.Primary, "0");
            var split = Instance(TimingSystemRole.Split, "1");
            var second = Instance(TimingSystemRole.Primary, "2");
            var third = Instance(TimingSystemRole.Primary, "3");

            List<ArucoTimingSettings> demoted = ArucoRoles.KeepSinglePrimary(new[] { first, split, null, second, third });

            Assert.Equal(new[] { second, third }, demoted);
            Assert.Equal(TimingSystemRole.Primary, first.Role);
            Assert.Equal(TimingSystemRole.Split, split.Role);
            Assert.Equal(TimingSystemRole.Split, second.Role);
            Assert.Equal(TimingSystemRole.Split, third.Role);
        }

        [Fact]
        public void KeepSinglePrimary_LeavesASinglePrimaryAlone()
        {
            var primary = Instance(TimingSystemRole.Primary, "0");
            var split = Instance(TimingSystemRole.Split, "1");

            Assert.Empty(ArucoRoles.KeepSinglePrimary(new[] { split, primary }));
            Assert.Equal(TimingSystemRole.Primary, primary.Role);
        }

        [Fact]
        public void Fgm_IsPrimaryOnly_SplitsKeepArucoMarkers()
        {
            var primary = new ArucoTimingSettings { Role = TimingSystemRole.Primary, MarkerType = MarkerType.FGM, MarkerThreshold = 3 };
            var split = new ArucoTimingSettings { Role = TimingSystemRole.Split, MarkerType = MarkerType.FGM, MarkerIds = "1" };

            Assert.True(primary.IsFgm);
            Assert.Equal("FGM", primary.MarkerLabel);
            Assert.Equal(1, ArucoTimingSettings.ThresholdFor(primary, primary));

            // A Split with FGM left over (e.g. demoted from Primary) still counts its ArUco IDs,
            // on the FGM Primary's Marker Threshold.
            Assert.False(split.IsFgm);
            Assert.Equal("Marker 1", split.MarkerLabel);
            Assert.Equal(3, ArucoTimingSettings.ThresholdFor(split, primary));

            // Demoting the Primary turns FGM off for it.
            primary.Role = TimingSystemRole.Split;
            Assert.False(primary.IsFgm);
        }
    }
}
