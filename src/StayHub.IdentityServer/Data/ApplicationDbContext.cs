using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StayHub.IdentityServer.Models;

namespace StayHub.IdentityServer.Data;

/// <summary>ASP.NET Identity IdentityServer'а: AspNetUsers, AspNetRoles, AspNetUserRoles, AspNetUserClaims ...</summary>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options);
