using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Autsheet.Cad
{
    /// <summary>Copies the selected catalogue insert, including its editable instance attributes.</summary>
    public static class CatalogueReference
    {
        /// <param name="sourceCircleCentreMm">Centre in ProfileGeometry's intrinsic mm coordinates.</param>
        /// <param name="destinationCircleCentreMm">Centre on the drawing in paper mm.</param>
        public static BlockReference Copy(Transaction tr, BlockTableRecord target, Database source,
            ObjectId picked, Point2d sourceCircleCentreMm, Point2d destinationCircleCentreMm)
        {
            if (picked.IsNull || picked.Database != source)
                throw new ArgumentException("The selected catalogue reference must belong to the source drawing.", nameof(picked));
            ObjectId copied;
            using (var read = source.TransactionManager.StartOpenCloseTransaction())
            {
                var original = read.GetObject(picked, OpenMode.ForRead) as BlockReference;
                if (original == null) throw new ArgumentException("Select a catalogue block reference.", nameof(picked));
                if (target.Database == source)
                    copied = Clone(source, picked, target, true);
                else
                {
                    var names = (BlockTable)tr.GetObject(target.Database.BlockTableId, OpenMode.ForRead);
                    bool collision = BlockDependencies(read, original)
                        .Any(id => names.Has(((BlockTableRecord)read.GetObject(id, OpenMode.ForRead)).Name));
                    copied = collision ? CloneWithDistinctDefinitions(source, picked, target, names)
                        : Clone(source, picked, target, false);
                }
            }

            var result = (BlockReference)tr.GetObject(copied, OpenMode.ForWrite);
            var definition = (BlockTableRecord)tr.GetObject(result.BlockTableRecord, OpenMode.ForRead);
            double mm = definition.Units == UnitsValue.Undefined ? 1 :
                UnitsConverter.GetConversionFactor(definition.Units, UnitsValue.Millimeters);
            var centreShift = new Vector3d(destinationCircleCentreMm.X - sourceCircleCentreMm.X,
                destinationCircleCentreMm.Y - sourceCircleCentreMm.Y, 0);
            var desired = Matrix3d.Displacement(centreShift) * Matrix3d.Scaling(mm, Point3d.Origin) *
                Matrix3d.Displacement(Point3d.Origin - definition.Origin);
            // Transform the entire insert once. Its owned attribute references then follow,
            // including any text positions edited independently of their original ATTDEF.
            // A model inserted at 1/25.4, rotated or mirrored still gives the canonical 1:1 view.
            result.TransformBy(desired * result.BlockTransform.Inverse());
            return result;
        }

        static ObjectId Clone(Database source, ObjectId id, BlockTableRecord target, bool sameDatabase)
        {
            var ids = new ObjectIdCollection(new[] { id });
            using (var mapping = new IdMapping())
            {
                if (sameDatabase) source.DeepCloneObjects(ids, target.ObjectId, mapping, false);
                else source.WblockCloneObjects(ids, target.ObjectId, mapping, DuplicateRecordCloning.Ignore, false);
                foreach (IdPair pair in mapping)
                    if (pair.Key == id && pair.IsCloned) return pair.Value;
            }
            throw new InvalidOperationException("AutoCAD did not clone the selected catalogue insert.");
        }

        static IEnumerable<ObjectId> BlockDependencies(Transaction tr, BlockReference instance)
        {
            var seen = new HashSet<ObjectId>();
            var pending = new Stack<ObjectId>();
            void Visit(BlockReference br)
            {
                pending.Push(br.BlockTableRecord);
                if (br.IsDynamicBlock) pending.Push(br.DynamicBlockTableRecord);
            }
            Visit(instance);
            while (pending.Count != 0)
            {
                var id = pending.Pop();
                if (!seen.Add(id)) continue;
                var block = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (!block.IsAnonymous && !block.IsLayout && !block.IsDependent) yield return id;
                foreach (ObjectId entity in block)
                    if (entity.ObjectClass.DxfName == "INSERT" && tr.GetObject(entity, OpenMode.ForRead) is BlockReference nested)
                        Visit(nested);
            }
        }

        static ObjectId CloneWithDistinctDefinitions(Database source, ObjectId original, BlockTableRecord target, BlockTable destinationNames)
        {
            // Ignore preserves existing sheet layers and text styles. A same-named block is
            // different: silently binding the catalogue reference to its geometry is unsafe.
            // Rename only conflicting definitions of a private temporary copy.
            using (var stage = new Database(true, true))
            {
                ObjectId staged;
                using (var edit = stage.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)edit.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(stage), OpenMode.ForWrite);
                    staged = Clone(source, original, model, false);
                    var instance = (BlockReference)edit.GetObject(staged, OpenMode.ForRead);
                    var names = (BlockTable)edit.GetObject(stage.BlockTableId, OpenMode.ForRead);
                    foreach (var id in BlockDependencies(edit, instance).ToList())
                    {
                        var block = (BlockTableRecord)edit.GetObject(id, OpenMode.ForRead);
                        if (!destinationNames.Has(block.Name)) continue;
                        string baseName = block.Name + "$catalogue";
                        string name = baseName;
                        int index = 1;
                        while (destinationNames.Has(name) || names.Has(name)) name = baseName + ++index;
                        block.UpgradeOpen();
                        block.Name = name;
                    }
                    edit.Commit();
                }
                return Clone(stage, staged, target, false);
            }
        }
    }
}
