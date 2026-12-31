namespace Inventory{
    /// <summary>Where a <see cref="PlayerInventory" /> is kept between runs, as the text the inventory writes itself.</summary>
    public interface IInventoryStorage{
        /// <summary>The saved text; null when nothing is saved.</summary>
        string Load();

        void Save(string text);
    }
}
