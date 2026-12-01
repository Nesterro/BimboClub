using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;

namespace DuctWallOpenings
{
    internal sealed class OpeningViewScope
    {
        private const double Tolerance = 1e-6;
        // The same net48 package runs in Revit versions before the linked-view collector was added.
        private static readonly ConstructorInfo LinkedViewCollector = typeof(FilteredElementCollector)
            .GetConstructor(new[] { typeof(Document), typeof(ElementId), typeof(ElementId) });

        private readonly Document _document;
        private readonly View _view;
        private readonly BoundingBoxXYZ _section;
        private readonly Transform _toSection;

        internal OpeningViewScope(Document document, View view)
        {
            _document = document;
            _view = view;
            if (view is View3D view3D && view3D.IsSectionBoxActive)
            {
                _section = view3D.GetSectionBox();
                _toSection = _section.Transform.Inverse;
            }
        }

        internal bool ContainsPlacement(XYZ point)
        {
            if (_section == null) return true;
            XYZ local = _toSection.OfPoint(point);
            return local.X >= _section.Min.X - Tolerance && local.X <= _section.Max.X + Tolerance &&
                   local.Y >= _section.Min.Y - Tolerance && local.Y <= _section.Max.Y + Tolerance &&
                   local.Z >= _section.Min.Z - Tolerance && local.Z <= _section.Max.Z + Tolerance;
        }

        internal IEnumerable<(Element Element, Transform ModelToProject)> Collect(ElementFilter filter)
        {
            using (var elements = InProjectView())
                foreach (Element element in elements.WherePasses(filter))
                    yield return (element, Transform.Identity);

            using (var links = InProjectView())
            {
                foreach (var link in links.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document linkedDocument = link.GetLinkDocument();
                    if (linkedDocument == null) continue;

                    Transform transform = link.GetTotalTransform();
                    bool useLinkedView = _view != null && LinkedViewCollector != null;
                    using (var elements = useLinkedView
                        ? (FilteredElementCollector)LinkedViewCollector.Invoke(new object[] { _document, _view.Id, link.Id })
                        : new FilteredElementCollector(linkedDocument))
                    {
                        Outline region = useLinkedView || _view == null ? null : LinkOutline(transform);
                        using (region)
                        {
                            elements.WherePasses(filter);
                            if (region != null)
                                elements.WherePasses(new BoundingBoxIntersectsFilter(region, Tolerance));
                            foreach (Element element in elements)
                                yield return (element, transform);
                        }
                    }
                }
            }
        }

        private FilteredElementCollector InProjectView() => _view == null
            ? new FilteredElementCollector(_document)
            : new FilteredElementCollector(_document, _view.Id);

        private Outline LinkOutline(Transform linkTransform)
        {
            // Before Revit 2024, use conservative bounds in link coordinates for candidate selection.
            BoundingBoxXYZ box = _section ?? (_view is View3D ? null : _view.get_BoundingBox(null));
            if (box == null) return null;

            Transform toLink = linkTransform.Inverse.Multiply(box.Transform);
            var points = new List<XYZ>(8);
            foreach (double x in new[] { box.Min.X, box.Max.X })
                foreach (double y in new[] { box.Min.Y, box.Max.Y })
                    foreach (double z in new[] { box.Min.Z, box.Max.Z })
                        points.Add(toLink.OfPoint(new XYZ(x, y, z)));
            return new Outline(new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
                               new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
        }
    }
}
