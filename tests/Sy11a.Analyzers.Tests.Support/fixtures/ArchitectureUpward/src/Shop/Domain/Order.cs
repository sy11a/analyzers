using System;

[assembly: CLSCompliant(false)]

namespace Shop.Domain;

public static class Order
{
    public static string Describe() => Shop.Web.Page.Title();
}
