using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using static RvtMcp.Plugin.Handlers.ReviewViewRules;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Builds a 3D view that shows given elements: a section box around them, a camera that looks at them and,
    /// by default, everything else faded. It edits only that one view, so no model element is changed or borrowed.
    /// </summary>
    public class CreateReviewViewHandler : IRevitCommand
    {
        public string Name => "create_review_view";
        public string Description => "Create or update a 3D view with a section box around given elements and the rest faded.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""element_ids"":{""type"":""array"",""items"":{""type"":""integer""}},""view_name"":{""type"":""string""},""pad_mm"":{""type"":""number""},""context"":{""type"":""string"",""enum"":[""fade"",""normal""]},""context_transparency"":{""type"":""integer""},""direction"":{""type"":""array"",""items"":{""type"":""number""}},""activate"":{""type"":""boolean""}},""required"":[""element_ids""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var uidoc = app.ActiveUIDocument;
            var doc = uidoc?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");
            if (doc.IsReadOnly || doc.IsModifiable) return CommandResult.Fail("The document cannot be edited now; nothing was changed.");

            Request request;
            try { request = Request.Parse(paramsJson); }
            catch (ArgumentException ex) { return CommandResult.Fail(ex.Message); }

            var view = FindView(doc, request.ViewName);
            var viewError = ExistingViewError(doc, view, request.ViewName);
            if (viewError != null) return CommandResult.Fail(viewError);

            var focus = new List<ElementId>();
            var boxes = new List<Box>();
            var missing = new List<long>();
            var noGeometry = new List<long>();
            foreach (var id in request.ElementIds)
            {
                var element = doc.GetElement(RevitCompat.ToElementId(id));
                var box = element?.get_BoundingBox(null);
                if (element == null) missing.Add(id);
                else if (box == null) noGeometry.Add(id);
                else
                {
                    focus.Add(element.Id);
                    boxes.Add(ToBox(box));
                }
            }
            if (focus.Count == 0)
                return CommandResult.Fail("None of element_ids is a model element with geometry; nothing was changed. "
                    + $"Missing: {List(missing)}. Without geometry: {List(noGeometry)}.");

            var sectionBox = SectionBox(boxes, request.PadMm);
            var created = view == null;
            int faded;
            using (var tx = new Transaction(doc, "MCP: Review view"))
            {
                if (tx.Start() != TransactionStatus.Started) return CommandResult.Fail("Revit did not start the transaction; nothing was changed.");
                view = view ?? Create3DView(doc, request.ViewName);
                // A template would override the display settings and hide what the review needs.
                view.ViewTemplateId = ElementId.InvalidElementId;
                view.DisplayStyle = DisplayStyle.Shading;
                view.DetailLevel = ViewDetailLevel.Fine;
                view.IsSectionBoxActive = true;
                view.SetSectionBox(new BoundingBoxXYZ { Min = ToXyz(sectionBox.Min), Max = ToXyz(sectionBox.Max) });
                var camera = LookAt(sectionBox, request.Direction);
                view.SetOrientation(new ViewOrientation3D(ToXyz(camera.Eye), ToXyz(camera.Up), ToXyz(camera.Forward)));
                doc.Regenerate();
                FitCrop(view, sectionBox);
                faded = ApplyGraphics(doc, view, focus, request);
                if (tx.Commit() != TransactionStatus.Committed)
                    return CommandResult.Fail("Revit did not commit the review view; nothing was changed.");
            }
            if (request.Activate) uidoc.ActiveView = view;

            return CommandResult.Ok(new
            {
                view_id = RevitCompat.GetId(view.Id),
                view_name = view.Name,
                created,
                section_box_mm = new { min = ToMm(sectionBox.Min), max = ToMm(sectionBox.Max) },
                focus_count = focus.Count,
                faded_count = faded,
                missing_element_ids = missing,
                no_geometry_element_ids = noGeometry,
                next_step = "Colour elements with revit_override_element_graphics (view_id), or export the view with revit_capture_view_image (view_id)."
            });
        }

        private static View3D FindView(Document doc, string name) =>
            new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && string.Equals(v.Name, name, StringComparison.Ordinal));

        /// <summary>Why the view with this name cannot be reused, or null.</summary>
        private static string ExistingViewError(Document doc, View3D view, string name)
        {
            if (view == null) return null;
            if (view.IsPerspective)
                return $"A perspective view is named '{name}'; a review view is isometric. Pass another view_name. Nothing was changed.";
            if (view.IsLocked)
                return $"The 3D view '{name}' is locked. Pass another view_name, or unlock the view in Revit. Nothing was changed.";
            if (!doc.IsWorkshared || WorksharingUtils.GetCheckoutStatus(doc, view.Id) != CheckoutStatus.OwnedByOtherUser) return null;
            var holder = WorksharingUtils.GetWorksharingTooltipInfo(doc, view.Id).Owner;
            return $"TASK: Review view refused; nothing was changed. The 3D view '{name}' is being edited by {(string.IsNullOrWhiteSpace(holder) ? "another user" : holder)}.\n"
                + "GUIDANCE: Call this tool again with another view_name, which creates a new view the user owns.\n"
                + "DO NOT RETRY: with the same view_name until the user says it was relinquished.";
        }

        private static View3D Create3DView(Document doc, string name)
        {
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional)
                ?? throw new InvalidOperationException("The model has no 3D view type.");
            var view = View3D.CreateIsometric(doc, type.Id);
            view.Name = name;
            return view;
        }

        /// <summary>
        /// Crops the view to the section box as the camera sees it. Without this the export frames the view's old
        /// extents, and the elements end up small in a corner of the image.
        /// </summary>
        private static void FitCrop(View3D view, Box sectionBox)
        {
            var crop = view.CropBox;
            var toView = crop.Transform.Inverse;
            var rectangle = CropAround(Corners(sectionBox).Select(c => toView.OfPoint(ToXyz(c))).Select(p => new Vector(p.X, p.Y, p.Z)));
            view.CropBoxActive = true;
            view.CropBoxVisible = false;
            view.CropBox = new BoundingBoxXYZ
            {
                Transform = crop.Transform,
                Min = new XYZ(rectangle.MinX, rectangle.MinY, crop.Min.Z),
                Max = new XYZ(rectangle.MaxX, rectangle.MaxY, crop.Max.Z)
            };
        }

        /// <summary>Clears what an earlier review left in the view, then fades the model elements around the focus.</summary>
        private static int ApplyGraphics(Document doc, View3D view, ICollection<ElementId> focus, Request request)
        {
            var focused = new HashSet<long>(focus.Select(RevitCompat.GetId));
            var fade = new OverrideGraphicSettings().SetHalftone(true).SetSurfaceTransparency(request.ContextTransparency);
            var faded = 0;
            foreach (var id in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds())
            {
                var context = request.FadeContext && !focused.Contains(RevitCompat.GetId(id))
                    && doc.GetElement(id)?.Category?.CategoryType == CategoryType.Model;
                view.SetElementOverrides(id, context ? fade : new OverrideGraphicSettings());
                if (context) faded++;
            }
            return faded;
        }

        private static Box ToBox(BoundingBoxXYZ box) =>
            new Box(new Vector(box.Min.X, box.Min.Y, box.Min.Z), new Vector(box.Max.X, box.Max.Y, box.Max.Z));

        private static XYZ ToXyz(Vector v) => new XYZ(v.X, v.Y, v.Z);

        private static string List(IReadOnlyCollection<long> ids) => ids.Count == 0 ? "none" : string.Join(", ", ids.Take(50));
    }
}
