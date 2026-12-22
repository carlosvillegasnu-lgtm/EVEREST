using PicoGK;

namespace Everest.Geometry;

public interface IGradedEvaluator
{
	bool TryIntersect(Voxels part, GradedField field, out Voxels? lattice, out string device);
}
