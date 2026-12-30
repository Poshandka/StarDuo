namespace StarDuo.ModRuntime;

// Implemented only on the audited device-side tile image. Old images and
// other hosts can read the same TMX maps with the ordinary public setters.
public interface IPlainTile
{
    void PrepareZeroTransforms();
}
