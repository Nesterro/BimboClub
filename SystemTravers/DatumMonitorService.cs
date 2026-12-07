using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace BimboClub
{
    internal static class DatumMonitorService
    {
        internal sealed class Report
        {
            internal int CopiedGrids;
            internal int CopiedLevels;
            internal int Matched;
            internal int Pinned;
            internal int Tracked;
            internal List<string> Issues { get; } = new List<string>();
        }

        internal static Report Monitor(Document document, RevitLinkInstance link)
        {
            var sourceDocument = link.GetLinkDocument() ?? throw new InvalidOperationException("Связь выгружена.");
            var transform = link.GetTotalTransform();
            if (!transform.BasisZ.IsAlmostEqualTo(XYZ.BasisZ))
                throw new InvalidOperationException("Вертикальная ось связи не совпадает с вертикалью проекта.");

            var sourceElements = GetDatums(sourceDocument).OrderBy(e => !(e is Level)).ThenBy(e => e.Name).ToList();
            var sourceIds = new HashSet<string>(sourceElements.Select(e => e.UniqueId));
            var localByName = GetDatums(document).ToLookup(NameKey, StringComparer.OrdinalIgnoreCase);
            var storage = new DatumMonitorStorage(document, link.UniqueId);
            var known = storage.Records.ToDictionary(record => record.SourceId);
            var claimed = new HashSet<string>(storage.Records.Select(record => record.HostId));
            var report = new Report();
            foreach (var record in storage.Records.Where(record => !sourceIds.Contains(record.SourceId)))
                report.Issues.Add($"{record.Label} — исходный элемент отсутствует в связи.");

            bool addedPairs = false;
            using (var transaction = new Transaction(document, "Мониторинг осей и уровней BimboClub"))
            {
                transaction.Start();
                foreach (var source in sourceElements)
                {
                    var label = source is Level ? $"Уровень «{source.Name}»" : $"Ось «{source.Name}»";
                    try
                    {
                        var geometry = new DatumGeometry(source, transform);
                        if (known.TryGetValue(source.UniqueId, out var record))
                        {
                            if (record.Name != source.Name)
                                report.Issues.Add($"{record.Label} — новое имя в связи «{source.Name}».");
                            if (record.SourceGeometry != geometry.Signature)
                                report.Issues.Add($"{record.Label} — изменилось положение или геометрия в связи.");

                            var monitored = document.GetElement(record.HostId);
                            if (monitored == null)
                            {
                                report.Issues.Add($"{record.Label} — местная копия отсутствует.");
                                continue;
                            }

                            if (new DatumGeometry(monitored, Transform.Identity).Signature != record.HostGeometry
                                || monitored.Name != record.Name)
                                report.Issues.Add($"{record.Label} — местная копия изменена.");

                            if (!monitored.Pinned)
                            {
                                using (var item = new SubTransaction(document))
                                {
                                    item.Start();
                                    monitored.Pinned = true;
                                    if (item.Commit() != TransactionStatus.Committed)
                                        throw new InvalidOperationException("Не удалось закрепить местную копию.");
                                }
                                report.Pinned++;
                            }
                            report.Tracked++;
                            continue;
                        }

                        var existing = localByName[NameKey(source)].ToList();
                        var target = existing.FirstOrDefault(e => !claimed.Contains(e.UniqueId)
                            && new DatumGeometry(e, Transform.Identity).Signature == geometry.Signature);
                        if (target == null && existing.Count > 0)
                        {
                            report.Issues.Add($"{label} — в проекте уже есть одноимённый элемент с другой геометрией или другой привязкой.");
                            continue;
                        }

                        bool copied = target == null;
                        using (var item = new SubTransaction(document))
                        {
                            item.Start();
                            target = target ?? geometry.Create(document, source.Name);
                            // Revit exposes the curve of a newly created grid only after regeneration.
                            if (copied && !(target is Level))
                                document.Regenerate();
                            bool pinned = Pin(target);
                            string storedGeometry = new DatumGeometry(target, Transform.Identity).Signature;
                            if (item.Commit() != TransactionStatus.Committed)
                                throw new InvalidOperationException("Не удалось сохранить элемент.");
                            storage.Records.Add(new DatumMonitorRecord
                            {
                                SourceId = source.UniqueId,
                                HostId = target.UniqueId,
                                Name = source.Name,
                                SourceGeometry = geometry.Signature,
                                HostGeometry = storedGeometry,
                                CopiedLevel = copied && source is Level
                            });
                            claimed.Add(target.UniqueId);
                            addedPairs = true;
                            if (pinned) report.Pinned++;
                        }

                        if (!copied) report.Matched++;
                        else if (source is Level) report.CopiedLevels++;
                        else report.CopiedGrids++;
                        report.Tracked++;
                    }
                    catch (Exception error) when (error is ArgumentException || error is InvalidOperationException
                        || error is Autodesk.Revit.Exceptions.ArgumentException || error is Autodesk.Revit.Exceptions.InvalidOperationException)
                    {
                        report.Issues.Add($"{label} — {error.Message}");
                    }
                }

                if (addedPairs)
                    storage.Save(document);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил операцию мониторинга.");
            }
            return report;
        }

        private static string NameKey(Element element) => (element is Level ? "L|" : "G|") + element.Name;

        private static bool Pin(Element element)
        {
            if (element.Pinned)
                return false;
            element.Pinned = true;
            return true;
        }

        private static IEnumerable<Element> GetDatums(Document document)
        {
            using (var collector = new FilteredElementCollector(document))
            {
                var datums = collector.WherePasses(new ElementMulticlassFilter(new[]
                    { typeof(Level), typeof(Grid), typeof(MultiSegmentGrid) })).ToElements();
                var segments = new HashSet<ElementId>(datums.OfType<MultiSegmentGrid>().SelectMany(grid => grid.GetGridIds()));
                return datums.Where(element => !segments.Contains(element.Id)).ToList();
            }
        }

        internal static List<Level> GetLevelsWithoutPlans(Document document, RevitLinkInstance link)
        {
            var source = link.GetLinkDocument();
            if (source == null)
                return new List<Level>();

            using (var collector = new FilteredElementCollector(document))
            {
                var existing = new HashSet<ElementId>(collector.OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                    .Where(view => !view.IsTemplate && view.ViewType == ViewType.FloorPlan && view.GenLevel != null)
                    .Select(view => view.GenLevel.Id));
                return new DatumMonitorStorage(document, link.UniqueId).Records
                    .Where(record => record.CopiedLevel && source.GetElement(record.SourceId) is Level)
                    .Select(record => document.GetElement(record.HostId) as Level)
                    .Where(level => level != null && !existing.Contains(level.Id))
                    .OrderBy(level => level.ProjectElevation).ToList();
            }
        }

        internal static int CreatePlans(Document document, RevitLinkInstance link, ViewFamilyType type)
        {
            var levels = GetLevelsWithoutPlans(document, link);
            if (levels.Count == 0)
                return 0;

            using (var transaction = new Transaction(document, "Планы по новым уровням"))
            {
                transaction.Start();
                foreach (var level in levels)
                    ViewPlan.Create(document, type.Id, level.Id);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил создание планов.");
            }
            return levels.Count;
        }

        private sealed class DatumGeometry
        {
            private readonly double _elevation;
            private readonly List<Curve> _curves;
            private readonly bool _multi;
            internal string Signature { get; }

            internal DatumGeometry(Element element, Transform transform)
            {
                if (element is Level level)
                {
                    _elevation = transform.OfPoint(new XYZ(0, 0, level.ProjectElevation)).Z;
                    Signature = "L|" + Length(_elevation);
                    return;
                }

                _multi = element is MultiSegmentGrid;
                var curves = element is MultiSegmentGrid multi
                    ? multi.GetGridIds().Select(id => ((Grid)multi.Document.GetElement(id)).Curve)
                    : new[] { ((Grid)element).Curve };
                _curves = curves.Select(curve => InProjectPlane(curve, transform)).ToList();
                Signature = (_multi ? "M|" : "G|") + string.Join("|", _curves.Select(CurveKey).OrderBy(key => key, StringComparer.Ordinal));
            }

            internal Element Create(Document document, string name)
            {
                Element datum;
                if (_curves == null)
                    datum = Level.Create(document, _elevation);
                else if (_multi)
                {
                    var plane = SketchPlane.Create(document, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
                    var gridType = document.GetDefaultElementTypeId(ElementTypeGroup.GridType);
                    var gridId = MultiSegmentGrid.Create(document, gridType, OrderSegments(_curves), plane.Id);
                    datum = document.GetElement(gridId);
                }
                else
                    datum = _curves[0] is Line line ? Grid.Create(document, line) : Grid.Create(document, (Arc)_curves[0]);

                datum.Name = name;
                return datum;
            }

            private static Curve InProjectPlane(Curve curve, Transform transform)
            {
                if (!(curve is Line || curve is Arc) || !curve.IsBound)
                    throw new InvalidOperationException("Геометрия оси недоступна для копирования.");

                XYZ Flatten(XYZ point)
                {
                    var projected = transform.OfPoint(point);
                    return new XYZ(projected.X, projected.Y, 0);
                }

                var start = Flatten(curve.GetEndPoint(0));
                var end = Flatten(curve.GetEndPoint(1));
                return curve is Line ? (Curve)Line.CreateBound(start, end)
                    : Arc.Create(start, end, Flatten(curve.Evaluate(0.5, true)));
            }

            private static string CurveKey(Curve curve)
            {
                string PointKey(XYZ point) => Length(point.X) + "," + Length(point.Y);
                string start = PointKey(curve.GetEndPoint(0));
                string end = PointKey(curve.GetEndPoint(1));
                if (string.CompareOrdinal(start, end) > 0)
                    (start, end) = (end, start);
                return start + ";" + end + (curve is Arc ? ";" + PointKey(curve.Evaluate(0.5, true)) : "");
            }

            private static string Length(double feet)
            {
                double millimeters = Math.Round(feet * 304.8, 2);
                return millimeters == 0 ? "0.00" : millimeters.ToString("0.00", CultureInfo.InvariantCulture);
            }

            private static CurveLoop OrderSegments(List<Curve> segments)
            {
                var remaining = new List<Curve>(segments);
                bool IsEnd(XYZ end) => remaining.Count(curve =>
                    curve.GetEndPoint(0).IsAlmostEqualTo(end) || curve.GetEndPoint(1).IsAlmostEqualTo(end)) == 1;
                var first = remaining.FirstOrDefault(curve => IsEnd(curve.GetEndPoint(0)) || IsEnd(curve.GetEndPoint(1)));
                if (first == null)
                    throw new InvalidOperationException("Не найдено начало составной оси.");

                var ordered = new CurveLoop();
                XYZ current = IsEnd(first.GetEndPoint(0)) ? first.GetEndPoint(0) : first.GetEndPoint(1);
                while (remaining.Count > 0)
                {
                    var next = remaining.FirstOrDefault(curve =>
                        curve.GetEndPoint(0).IsAlmostEqualTo(current) || curve.GetEndPoint(1).IsAlmostEqualTo(current));
                    if (next == null)
                        throw new InvalidOperationException("Сегменты составной оси не образуют непрерывную линию.");
                    remaining.Remove(next);
                    var connected = next.GetEndPoint(0).IsAlmostEqualTo(current) ? next : next.CreateReversed();
                    ordered.Append(connected);
                    current = connected.GetEndPoint(1);
                }
                return ordered;
            }
        }
    }
}
