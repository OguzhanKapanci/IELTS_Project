using System.Diagnostics;
using IELTS_Project.Models;
using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    public class HomeController : Controller
    {  
        public IActionResult Index()
        {
            return View();
        }

    }
}
