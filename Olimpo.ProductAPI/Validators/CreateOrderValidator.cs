using Olimpo.ProductAPI.Model.DTOs;
using FluentValidation;

namespace Olimpo.ProductAPI.Validators
{
    public class CreateOrderValidator : AbstractValidator<CreateOrderDTO>
    {
        public CreateOrderValidator() 
        {
            RuleFor(order => order.NomeCompleto)
                .NotEmpty().WithMessage("O nome completo é obrigatório.")
                .MaximumLength(100).WithMessage("O nome completo deve ter no máximo 100 caracteres.");
            
            RuleFor(order => order.Email)
                .NotEmpty().WithMessage("O email é obrigatório.")
                .EmailAddress().WithMessage("O email deve ser válido.")
                .MaximumLength(100).WithMessage("O email deve ter no máximo 100 caracteres.");
           
            RuleFor(order => order.Telefone)
                .NotEmpty().WithMessage("O telefone é obrigatório.")
                .Matches(@"^\+?[1-9]\d{1,14}$").WithMessage("O telefone deve ser válido (ex.: +5581999999999).")
                .MaximumLength(15).WithMessage("O telefone deve ter no máximo 15 caracteres.");

            // Endereço só é obrigatório para entrega
            When(order => !order.Retirada, () =>
            {
                RuleFor(o => o.Cep)
                    .NotEmpty().WithMessage("CEP é obrigatório")
                    .Matches(@"^\d{8}$").WithMessage("CEP deve ter 8 dígitos (apenas números)");

                RuleFor(order => order.Rua)
                    .NotEmpty().WithMessage("A rua é obrigatória.")
                    .MaximumLength(150).WithMessage("A rua deve ter no máximo 150 caracteres.");

                RuleFor(order => order.Numero)
                    .NotEmpty().WithMessage("O número é obrigatório.")
                    .MaximumLength(10).WithMessage("O número deve ter no máximo 10 caracteres.");

                RuleFor(order => order.Estado)
                    .NotEmpty().WithMessage("O estado é obrigatório.")
                    .Length(2).WithMessage("Use a sigla do estado (ex.: PE).");

                RuleFor(order => order.Bairro)
                    .NotEmpty().WithMessage("O bairro é obrigatório.")
                    .MaximumLength(100).WithMessage("O bairro deve ter no máximo 100 caracteres.");

                RuleFor(order => order.Cidade)
                    .NotEmpty().WithMessage("A cidade é obrigatória.")
                    .MaximumLength(100).WithMessage("A cidade deve ter no máximo 100 caracteres.");
            });

            RuleFor(order => order.Complemento)
                .MaximumLength(250).WithMessage("O complemento deve ter no máximo 250 caracteres.");

            // Na retirada, o cliente precisa dizer quem vai buscar
            When(order => order.Retirada, () =>
            {
                RuleFor(order => order.QuemRetira)
                    .NotEmpty().WithMessage("Informe quem vai retirar o pedido.")
                    .Must(q => q == "cliente" || q == "entregador")
                    .WithMessage("Quem vai retirar deve ser 'cliente' ou 'entregador'.");
            });

            RuleFor(order => order.Observacoes)
                .MaximumLength(300).WithMessage("As observações devem ter no máximo 300 caracteres.");

            RuleFor(order => order.Items)
                .NotEmpty().WithMessage("O pedido deve conter pelo menos um item.")
                .Must(items => items != null && items.Count > 0)
                .WithMessage("O pedido deve conter pelo menos um item.");
            
            RuleForEach(order => order.Items).SetValidator(new CreateOrderItemValidator());
        }
    }
    public class CreateOrderItemValidator : AbstractValidator<CreateOrderItemDTO>
    {
        public CreateOrderItemValidator()
        {
            RuleFor(item => item.ProductId)
                .GreaterThan(0).WithMessage("O ID do produto deve ser maior que zero.");
            
            RuleFor(item => item.Quantity)
                .GreaterThan(0).WithMessage("A quantidade deve ser maior que zero.")
                .LessThanOrEqualTo(20).WithMessage("Quantidade máxima por item: 20.");
        }
    }
}
