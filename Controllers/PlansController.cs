using System.Security.Claims;
using IELTS_Project.Models;
using IELTS_Project.Services;
using IELTS_Project.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    // Üyelik planları sayfası. Sadece bilgi gösterir: planı değiştiren bir istek yok
    // (plan yalnızca sunucu tarafında, ödeme altyapısı eklendiğinde atanacak).
    public class PlansController : Controller
    {
        private readonly MembershipService _membership;

        public PlansController(MembershipService membership)
        {
            _membership = membership;
        }

        // GET /Plans
        public async Task<IActionResult> Index(MembershipPlan? oner = null)
        {
            var vm = new PlansVm { Plans = Plans.All.Select(PlanCardVm.From).ToList(), Suggested = oner };

            if (User.Identity?.IsAuthenticated == true)
            {
                var current = await _membership.GetAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
                vm.Current = current.Rules.Plan;
                vm.CurrentName = current.Rules.Name;
                vm.ExpiresAt = current.ExpiresAt;
                vm.PaidExpired = current.PaidExpired;
            }

            return View(vm);
        }
    }
}
