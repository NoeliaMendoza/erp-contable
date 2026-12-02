using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using ERP.Modules.Accounting.Validators;

namespace ERP.UnitTests.Accounting;

/// <summary>
/// Reglas de los períodos contables (ACC-04, segunda entrega de #36): rangos mensuales, límites de
/// fecha y transiciones con su motivo. El solapamiento entre períodos lo garantiza la base y se
/// comprueba en las pruebas de integración.
/// </summary>
public sealed class AccountingPeriodTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private static AccountingPeriod Month(int year = 2026, int month = 11) =>
        AccountingPeriod.ForMonth(Guid.NewGuid(), year, month, Now, Guid.NewGuid());

    [Theory]
    [InlineData(2026, 11, "2026-11", 30)]
    [InlineData(2026, 2, "2026-02", 28)]
    [InlineData(2032, 2, "2032-02", 29)]
    [InlineData(2026, 12, "2026-12", 31)]
    public void El_mes_abarca_el_mes_natural_completo(int year, int month, string name, int lastDay)
    {
        var period = AccountingPeriod.ForMonth(Guid.NewGuid(), year, month, Now, null);

        Assert.Equal(name, period.Name);
        Assert.Equal(new DateOnly(year, month, 1), period.StartDate);
        Assert.Equal(new DateOnly(year, month, lastDay), period.EndDate);
        Assert.True(period.IsOpen);
        Assert.Equal(Now, period.CreatedAtUtc);
        Assert.Null(period.ClosedAtUtc);
        Assert.Null(period.LastReason);
    }

    [Theory]
    [InlineData(2026, 0)]
    [InlineData(2026, 13)]
    [InlineData(1999, 1)]
    [InlineData(2101, 1)]
    public void Un_ano_o_mes_imposible_se_rechaza(int year, int month) =>
        Assert.Equal("period_month_invalid", Assert.Throws<DomainException>(
            () => AccountingPeriod.ForMonth(Guid.NewGuid(), year, month, Now, null)).Code);

    [Fact]
    public void Los_dos_extremos_del_rango_pertenecen_al_periodo()
    {
        var period = Month(2026, 11);

        Assert.True(period.Contains(new DateOnly(2026, 11, 1)));
        Assert.True(period.Contains(new DateOnly(2026, 11, 30)));
        Assert.True(period.Contains(new DateOnly(2026, 11, 15)));
        Assert.False(period.Contains(new DateOnly(2026, 10, 31)));
        Assert.False(period.Contains(new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public void Un_rango_invertido_o_un_nombre_vacio_se_rechazan()
    {
        var tenant = Guid.NewGuid();

        Assert.Equal("period_range_invalid", Assert.Throws<DomainException>(() => AccountingPeriod.Create(
            tenant, "2026-11", new DateOnly(2026, 11, 30), new DateOnly(2026, 11, 1), Now, null)).Code);
        Assert.Equal("period_name_invalid", Assert.Throws<DomainException>(() => AccountingPeriod.Create(
            tenant, "   ", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), Now, null)).Code);
        Assert.Equal("period_name_invalid", Assert.Throws<DomainException>(() => AccountingPeriod.Create(
            tenant, new string('x', AccountingPeriod.NameMaxLength + 1),
            new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), Now, null)).Code);
    }

    [Fact]
    public void Un_periodo_de_un_solo_dia_es_valido()
    {
        var day = new DateOnly(2026, 11, 29);

        var period = AccountingPeriod.Create(Guid.NewGuid(), "cierre", day, day, Now, null);

        Assert.True(period.Contains(day));
        Assert.Equal(day, period.EndDate);
    }

    [Fact]
    public void El_cierre_registra_instante_usuario_y_motivo_recortado()
    {
        var user = Guid.NewGuid();
        var period = Month();

        period.Close("  cierre de noviembre  ", Now, user);

        Assert.False(period.IsOpen);
        Assert.Equal(AccountingPeriodStatus.Closed, period.Status);
        Assert.Equal(Now, period.ClosedAtUtc);
        Assert.Equal(user, period.ClosedBy);
        Assert.Equal("cierre de noviembre", period.LastReason);
    }

    [Fact]
    public void El_cierre_admite_no_indicar_motivo()
    {
        var period = Month();

        period.Close("   ", Now, null);

        Assert.False(period.IsOpen);
        Assert.Null(period.LastReason);
    }

    [Fact]
    public void La_reapertura_exige_motivo_y_no_cambia_el_estado_si_falta()
    {
        var period = Month();
        period.Close(null, Now, null);

        Assert.Equal("period_reason_required",
            Assert.Throws<DomainException>(() => period.Reopen("  ", Now, null)).Code);
        Assert.False(period.IsOpen);
        Assert.Null(period.ReopenedAtUtc);
    }

    [Fact]
    public void Un_motivo_demasiado_largo_se_rechaza_al_cerrar_y_al_reabrir()
    {
        var tooLong = new string('x', AccountingPeriod.ReasonMaxLength + 1);
        var closing = Month();
        var reopening = Month();
        reopening.Close(null, Now, null);

        Assert.Equal("period_reason_invalid", Assert.Throws<DomainException>(() => closing.Close(tooLong, Now, null)).Code);
        Assert.Equal("period_reason_invalid", Assert.Throws<DomainException>(() => reopening.Reopen(tooLong, Now, null)).Code);
        Assert.True(closing.IsOpen);
        Assert.False(reopening.IsOpen);
    }

    [Fact]
    public void La_reapertura_conserva_el_cierre_anterior_como_rastro()
    {
        var closer = Guid.NewGuid();
        var reopener = Guid.NewGuid();
        var period = Month();
        period.Close("cierre", Now, closer);

        period.Reopen("ajuste de gerencia", Now.AddHours(1), reopener);

        Assert.True(period.IsOpen);
        Assert.Equal(Now, period.ClosedAtUtc);
        Assert.Equal(closer, period.ClosedBy);
        Assert.Equal(Now.AddHours(1), period.ReopenedAtUtc);
        Assert.Equal(reopener, period.ReopenedBy);
        Assert.Equal("ajuste de gerencia", period.LastReason);
    }

    [Fact]
    public void Cerrar_dos_veces_o_reabrir_lo_abierto_son_conflictos()
    {
        var period = Month();

        Assert.Equal("period_already_open", Assert.Throws<ConflictException>(() => period.Reopen("x", Now, null)).Code);
        period.Close(null, Now, null);
        Assert.Equal("period_already_closed", Assert.Throws<ConflictException>(() => period.Close(null, Now, null)).Code);
    }

    [Fact]
    public void El_evento_del_historial_guarda_empresa_periodo_accion_y_hora_utc()
    {
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        var period = AccountingPeriod.ForMonth(tenant, 2026, 11, Now, user);

        var created = AccountingPeriodEvent.Create(tenant, period.Id, AccountingPeriodAction.Created, null, Now, user);
        var reopened = AccountingPeriodEvent.Create(
            tenant, period.Id, AccountingPeriodAction.Reopened, "ajuste", Now.AddDays(1), user);

        Assert.Equal(tenant, created.TenantId);
        Assert.Equal(period.Id, created.PeriodId);
        Assert.Equal(AccountingPeriodAction.Created, created.Action);
        Assert.Null(created.Reason);
        Assert.Equal(TimeSpan.Zero, created.AtUtc.Offset);
        Assert.Equal(user, created.ByUser);
        Assert.Equal("ajuste", reopened.Reason);
        Assert.NotEqual(created.Id, reopened.Id);
    }

    [Theory]
    [InlineData(2026, 11, true)]
    [InlineData(1999, 11, false)]
    [InlineData(2101, 11, false)]
    [InlineData(2026, 0, false)]
    [InlineData(2026, 13, false)]
    public void El_validador_del_alta_acepta_solo_anos_y_meses_posibles(int year, int month, bool valid) =>
        Assert.Equal(valid, new CreateAccountingPeriodRequestValidator()
            .Validate(new CreateAccountingPeriodRequest(year, month)).IsValid);

    [Fact]
    public void El_validador_de_reapertura_exige_motivo_y_limita_su_longitud()
    {
        var validator = new ReopenPeriodRequestValidator();

        Assert.False(validator.Validate(new ReopenPeriodRequest("   ")).IsValid);
        Assert.False(validator.Validate(new ReopenPeriodRequest(new string('x', AccountingPeriod.ReasonMaxLength + 1))).IsValid);
        Assert.True(validator.Validate(new ReopenPeriodRequest("ajuste")).IsValid);
        Assert.True(new ClosePeriodRequestValidator().Validate(new ClosePeriodRequest()).IsValid);
        Assert.False(new ClosePeriodRequestValidator()
            .Validate(new ClosePeriodRequest { Reason = new string('x', AccountingPeriod.ReasonMaxLength + 1) }).IsValid);
        Assert.False(new GenerateYearRequestValidator().Validate(new GenerateYearRequest(1999)).IsValid);
        Assert.True(new GenerateYearRequestValidator().Validate(new GenerateYearRequest(2026)).IsValid);
    }
}
