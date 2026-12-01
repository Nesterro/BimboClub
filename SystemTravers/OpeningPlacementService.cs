using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace BimboClub
{
    internal static class OpeningPlacementService
    {
        private const double PositionTolerance = 1e-6;

        internal static FamilyInstance Place(Document doc, FamilySymbol symbol, XYZ projectPoint, Level level, Element host = null)
        {
            var placementType = symbol.Family.FamilyPlacementType;
            var insertionPoint = projectPoint;
            if (placementType == FamilyPlacementType.OneLevelBased || placementType == FamilyPlacementType.OneLevelBasedHosted)
                insertionPoint = new XYZ(projectPoint.X, projectPoint.Y, projectPoint.Z - level.ProjectElevation);

            var instance = host == null
                ? doc.Create.NewFamilyInstance(insertionPoint, symbol, level, StructuralType.NonStructural)
                : doc.Create.NewFamilyInstance(insertionPoint, symbol, host, level, StructuralType.NonStructural);
            if (instance == null) throw new InvalidOperationException("Не удалось разместить семейство отверстия.");

            doc.Regenerate();
            XYZ correction = projectPoint - GetInsertionPoint(instance);
            if (correction.GetLength() > PositionTolerance)
            {
                ElementTransformUtils.MoveElement(doc, instance.Id, correction);
                doc.Regenerate();
                if (GetInsertionPoint(instance).DistanceTo(projectPoint) > PositionTolerance)
                    throw new InvalidOperationException("Семейство отверстия не сохранило положение на пересечении.");
            }
            return instance;
        }

        private static XYZ GetInsertionPoint(FamilyInstance instance) =>
            (instance.Location as LocationPoint)?.Point ?? instance.GetTransform().Origin;
    }
}
