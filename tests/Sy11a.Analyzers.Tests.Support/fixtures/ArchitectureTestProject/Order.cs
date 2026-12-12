using System;

[assembly: CLSCompliant(false)]

namespace Tests.Domain;

public static class Order
{
    public static string Describe() => Tests.Web.Page.Title();
}
