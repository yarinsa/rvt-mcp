using System;
using RvtMcp.Plugin.Handlers;
using Xunit;
using static RvtMcp.Plugin.Handlers.ReviewViewRules;

namespace RvtMcp.Tests
{
    public class ReviewViewRulesTests
    {
        [Fact]
        public void Parse_applies_defaults_and_drops_repeated_ids()
        {
            var r = Request.Parse("{\"element_ids\":[5,7,5]}");
            Assert.Equal(new long[] { 5, 7 }, r.ElementIds);
            Assert.Equal(DefaultViewName, r.ViewName);
            Assert.Equal(DefaultPadMm, r.PadMm);
            Assert.True(r.FadeContext);
            Assert.Equal(DefaultContextTransparency, r.ContextTransparency);
            Assert.False(r.Activate);
        }

        [Theory]
        [InlineData("{}", "element_ids")]
        [InlineData("{\"element_ids\":[]}", "element_ids")]
        [InlineData("{\"element_ids\":[\"a\"]}", "element_ids")]
        [InlineData("{\"element_ids\":[1],\"pad_mm\":-1}", "pad_mm")]
        [InlineData("{\"element_ids\":[1],\"context\":\"hide\"}", "context")]
        [InlineData("{\"element_ids\":[1],\"context_transparency\":101}", "context_transparency")]
        [InlineData("{\"element_ids\":[1],\"direction\":[0,0,0]}", "direction")]
        [InlineData("{\"element_ids\":[1],\"direction\":[1,2]}", "direction")]
        [InlineData("{\"element_ids\":[1],\"view_name\":\"{3D}\"}", "view_name")]
        public void Parse_refuses_bad_input_and_names_the_parameter(string json, string parameter)
        {
            var ex = Assert.Throws<ArgumentException>(() => Request.Parse(json));
            Assert.Contains(parameter, ex.Message);
        }

        [Fact]
        public void Section_box_holds_every_element_plus_the_pad()
        {
            var a = new Box(new Vector(0, 0, 0), new Vector(1, 1, 1));
            var b = new Box(new Vector(5, -2, 3), new Vector(6, 0, 4));
            var box = SectionBox(new[] { a, b }, 304.8);
            Assert.Equal(new Vector(-1, -3, -1), box.Min);
            Assert.Equal(new Vector(7, 2, 5), box.Max);
        }

        [Fact]
        public void Camera_stands_outside_the_box_and_looks_at_its_centre()
        {
            var box = new Box(new Vector(0, 0, 0), new Vector(10, 10, 10));
            var c = LookAt(box, new Vector(-1, 1, -1));
            var toCentre = (box.Center - c.Eye).Normalized;
            Assert.True(toCentre.Dot(c.Forward) > 0.9999);
            Assert.True((box.Center - c.Eye).Length > box.Diagonal / 2);
            Assert.Equal(0, c.Up.Dot(c.Forward), 9);
            Assert.True(c.Up.Z > 0);
        }

        [Fact]
        public void Camera_looking_straight_down_keeps_north_up()
        {
            var c = LookAt(new Box(new Vector(0, 0, 0), new Vector(1, 1, 1)), new Vector(0, 0, -1));
            Assert.Equal(1, c.Up.Y, 9);
        }
    
        [Fact]
        public void Crop_holds_every_point_with_a_margin_of_the_longer_side()
        {
            var crop = CropAround(new[] { new Vector(0, 0, 5), new Vector(10, 4, -3) }, 0.1);
            Assert.Equal((-1.0, -1.0, 11.0, 5.0), crop);
        }

        [Fact]
        public void A_box_has_eight_distinct_corners()
        {
            var corners = System.Linq.Enumerable.ToList(Corners(new Box(new Vector(0, 0, 0), new Vector(1, 2, 3))));
            Assert.Equal(8, System.Linq.Enumerable.Count(System.Linq.Enumerable.Distinct(corners)));
            Assert.Contains(new Vector(1, 2, 3), corners);
        }
    }
}
