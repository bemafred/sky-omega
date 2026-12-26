#:property TargetFramework=net10.0
#:property PublishAot=false
// Probe 161's target: an exception caught through a filter, then one of the runtime's own that nobody catches.
int caught = Thrower.Catch(7);
Console.WriteLine(caught);
Thrower.Divide(caught, 0);

static class Thrower
{
    public static int Catch(int seven)
    {
        try { Throw(seven); }
        catch (InvalidOperationException e) when (Wanted(e)) { seven++; }   // CATCH
        return seven;
    }

    static void Throw(int given)
    {
        int mine = given * 2;
        throw new InvalidOperationException("thrown " + mine);   // THROW
    }

    static bool Wanted(Exception e) => e.Message.Length > 0;   // FILTER

    public static int Divide(int a, int b) => a / b;   // DIVIDE
}
