// All coordinates are relative to the safe area. Keep the two utility buttons
// beside one another and give up logo space first in short landscape windows.
internal readonly struct HomeLayout
{
    internal readonly double Width, PrimaryHeight, MenuHeight, PairHeight, ColumnGap;
    internal readonly double PrimaryY, MenuY, PairY, FooterY, FooterHeight, FooterInset;
    internal readonly double LogoY, LogoWidth, SignHeight;

    internal HomeLayout(double width, double height, bool hasCheckpoint)
    {
        bool landscape = height < 500;
        bool tablet = !landscape && width >= 650 && height >= 650;
        bool small = !landscape && !tablet && height < 710;
        double Pick(double phone, double compact, double wide, double pad) =>
            tablet ? pad : landscape ? wide : small ? compact : phone;

        Width = Math.Min(Math.Max(0, width - 28), Pick(310, 302, 310, 404));
        PrimaryHeight = hasCheckpoint ? Pick(88, 80, 68, 108) : Pick(72, 66, 60, 88);
        MenuHeight = hasCheckpoint ? Pick(62, 55, 46, 78) : 0;
        ColumnGap = Pick(12, 10, 12, 14);
        PairHeight = Pick(56, 52, 46, 68);
        double firstGap = hasCheckpoint ? Pick(12, 10, 8, 14) : 0;
        double lastGap = Pick(26, 19, 13, 30);
        double total = PrimaryHeight + firstGap + MenuHeight + lastGap + PairHeight;
        FooterHeight = Pick(46, 44, 46, 58);
        FooterInset = Pick(17, 14, 18, 42);
        FooterY = height - FooterHeight - Pick(14, 20, 9, 17);
        PrimaryY = Math.Max(0, Math.Min(height * Pick(.566, .543, .602, .590) - total / 2,
            FooterY - total - Pick(30, 28, 11, 22)));
        MenuY = PrimaryY + PrimaryHeight + firstGap;
        PairY = MenuY + MenuHeight + lastGap;
        double logoSpace = Math.Max(0, PrimaryY - Pick(56, 39, 9, 33) - 6);
        SignHeight = Math.Min(Pick(54, 47, 36, 78), logoSpace * .35);
        LogoWidth = Math.Min(Math.Min(width * .84, Pick(330, 305, 246, 568)), (logoSpace - SignHeight) * 3);
        LogoY = Math.Max(0, Math.Min(height * Pick(.107, .057, .027, .055),
            logoSpace + 6 - SignHeight - LogoWidth / 3));
    }
}
